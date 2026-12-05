"""Folder Drop: a sample nekodrop plugin (docs/PLUGINS.md).

It speaks the bridge protocol without any network, so every part of a share
protocol can be tried on one PC:

* one device, "Outbox folder", appears while nekodrop looks for devices;
  sending to it copies the files into <data>\\outbox (the --data folder nekodrop
  passes, the module's own; the outbox setting can pick another folder);
* a file put into <data>\\inbox arrives as a request; accepted, it moves to the
  save folder nekodrop passed with --folder.

Protocol: one JSON object per line. nekodrop -> plugin on stdin
(config, look, send, answer, cancel, reply, quit); plugin -> nekodrop on stdout
(peer, peer_gone, asked, incoming, stored, lost, send, and calls such as
notify). Logs go to stderr. docs/MODULE-GUIDE.md explains every message.
"""
import argparse
import json
import os
import shutil
import sys
import threading
import time
from pathlib import Path

OUT = threading.Lock()
SEQ = [0]


def emit(event, **data):
    with OUT:
        print(json.dumps(dict(event=event, **data), ensure_ascii=False), flush=True)


def call(name, **data):
    """A call to nekodrop (needs its permission in plugin.json); the answer comes as {"do": "reply", "seq": n}."""
    with OUT:
        SEQ[0] += 1
        print(json.dumps(dict(call=name, seq=SEQ[0], **data), ensure_ascii=False), flush=True)


def log(text):
    print(text, file=sys.stderr, flush=True)


class FolderDrop:
    def __init__(self, folder, config, data):
        # nekodrop runs modules in a sandbox: they may write their --data folder, the
        # save folder (with receive-files) and folders the user picked in their settings.
        root = Path(data) if data else Path(os.environ.get('USERPROFILE') or Path.home()) / 'nekodrop-folder-drop'
        # Settings the user chose in nekodrop (plugin.json "settings"), sent once at start.
        self.outbox = Path(config.get('outbox') or root / 'outbox')
        self.notify_sent = bool(config.get('notifySent', True))
        self.inbox = root / 'inbox'
        self.outbox.mkdir(parents=True, exist_ok=True)
        self.inbox.mkdir(parents=True, exist_ok=True)
        self.save = Path(folder)
        self.looking = False
        self.asked = {}       # request id -> inbox file
        self.seen = set()     # inbox files already offered
        self.cancelled = set()

    # --- devices
    def look(self, on):
        if on and not self.looking:
            emit('peer', id='outbox', name='Outbox folder', model='Folder Drop')
        elif not on and self.looking:
            emit('peer_gone', id='outbox')
        self.looking = on

    # --- sending: nekodrop's send id, the peer id (without nekodrop's prefix), paths
    def send(self, job, peer, files):
        if peer != 'outbox':
            emit('send', id=job, state='failed', reason='unknown device')
            return
        total = sum(Path(f).stat().st_size for f in files if Path(f).is_file())
        done = 0
        emit('send', id=job, state='sending', done=0, total=total)
        for f in files:
            if job in self.cancelled:
                emit('send', id=job, state='cancelled')
                return
            src = Path(f)
            if src.is_file():
                shutil.copy2(src, self.outbox / src.name)
                done += src.stat().st_size
                emit('send', id=job, state='sending', done=done, total=total)
        emit('send', id=job, state='sent')
        if self.notify_sent:
            call('notify', title='Folder Drop', text=f'{len(files)} file(s) copied to {self.outbox}')

    # --- receiving: offer each new inbox file once
    def watch(self):
        while True:
            for f in sorted(self.inbox.iterdir()):
                if f.is_file() and f not in self.seen:
                    self.seen.add(f)
                    rid = 'r%d' % len(self.seen)
                    self.asked[rid] = f
                    emit('asked', id=rid, sender='Inbox folder', model='Folder Drop', waits=True,
                         total=f.stat().st_size, files=[{'name': f.name, 'type': ''}])
            time.sleep(1)

    def answer(self, rid, accept):
        f = self.asked.pop(rid, None)
        if f is None:
            return
        if not accept:
            emit('lost', id=rid, reason='declined')
            return
        size = f.stat().st_size
        emit('incoming', id=rid, done=0, total=size)
        self.save.mkdir(parents=True, exist_ok=True)
        target = self.save / f.name
        n = 1
        while target.exists():
            target = self.save / f'{f.stem} ({n}){f.suffix}'
            n += 1
        shutil.move(str(f), target)
        emit('incoming', id=rid, done=size, total=size)
        emit('stored', id=rid, names=[target.name])


def main():
    p = argparse.ArgumentParser()
    p.add_argument('--address', default='')   # this PC's LAN IPv4 (unused here)
    p.add_argument('--prefix', type=int, default=24)
    p.add_argument('--name', default='nekodrop')  # this PC's name as the user set it
    p.add_argument('--folder', default=str(Path.home() / 'Downloads'))
    p.add_argument('--data', default='')  # this module's own folder for its files (under %LocalAppData%)
    p.add_argument('--selftest', action='store_true')
    args = p.parse_args()
    if args.selftest:
        print('folder-drop selftest: ok')
        return 0
    # The first line nekodrop writes is {"do": "config", "values": {...}}.
    config = {}
    first = sys.stdin.readline()
    try:
        cmd = json.loads(first)
        if cmd.get('do') == 'config' and isinstance(cmd.get('values'), dict):
            config = cmd['values']
    except ValueError:
        pass
    drop = FolderDrop(args.folder, config, args.data)
    threading.Thread(target=drop.watch, daemon=True).start()
    log(f'folder-drop: outbox {drop.outbox}, inbox {drop.inbox}, data {args.data}')
    for line in sys.stdin:
        try:
            cmd = json.loads(line)
        except ValueError:
            continue
        kind = cmd.get('do')
        if kind == 'look':
            drop.look(bool(cmd.get('on')))
        elif kind == 'send':
            files = [str(f) for f in cmd.get('files') or [] if isinstance(f, str)]
            threading.Thread(target=drop.send, args=(str(cmd.get('id', '')), str(cmd.get('peer', '')), files), daemon=True).start()
        elif kind == 'answer':
            drop.answer(str(cmd.get('id', '')), bool(cmd.get('accept')))
        elif kind == 'cancel':
            drop.cancelled.add(str(cmd.get('id', '')))
        elif kind == 'reply':
            if not cmd.get('ok'):
                log(f"folder-drop: call {cmd.get('seq')} refused: {cmd.get('error')}")
        elif kind == 'quit':
            break
    return 0


if __name__ == '__main__':
    sys.exit(main())
