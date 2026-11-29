# SPDX-License-Identifier: MIT
"""Lifecycle and re-pulsing of the Bluetooth beacon subprocess."""
import logging
import os
import subprocess
import tempfile
import time

BEACON_SCRIPT = os.path.join(os.path.dirname(os.path.dirname(os.path.abspath(__file__))),
                             'scripts', 'airdrop-beacon.ps1')
BEACON_READY = 'advertising'


class Beacon:
    """The Bluetooth advertisement that makes Apple devices nearby turn AWDL
    on and announce AirDrop. Windows PowerShell sends it: it reaches the
    Bluetooth API with nothing installed."""

    def __init__(self, script=BEACON_SCRIPT):
        self.script = script
        self.process = None
        self.on = False
        self.said = ''  # why it is off
        self._pulse_file = None  # nekodrop: BLE re-pulse trigger

    def __enter__(self):
        shell = os.path.join(os.environ.get('SYSTEMROOT', r'C:\Windows'), 'System32',
                             'WindowsPowerShell', 'v1.0', 'powershell.exe')
        try:
            # A PC that never ran a script of its own refuses script files; this
            # one is the project's, and the setting holds for this process only.
            self._pulse_file = os.path.join(tempfile.gettempdir(), f'nekodrop-beacon-{os.getpid()}-{id(self)}.pulse')
            env = os.environ.copy()
            env['NEKODROP_BEACON_PULSE'] = self._pulse_file
            self.process = subprocess.Popen(
                [shell, '-NoProfile', '-NonInteractive', '-ExecutionPolicy', 'Bypass',
                 '-File', self.script],
                stdin=subprocess.DEVNULL, stdout=subprocess.PIPE,
                stderr=subprocess.STDOUT, text=True, env=env)
            said = self.process.stdout.readline().strip()
        except OSError as error:
            said = str(error)
        self.on = said == BEACON_READY
        self.said = '' if self.on else said or 'no answer'
        if self.on:
            logging.info('Bluetooth beacon on')
        else:
            logging.warning('no Bluetooth beacon (%s): a receiver shows up only while '
                            'its own share sheet is open', said or 'no answer')
        return self

    def repulse(self):
        """Signal airdrop-beacon.ps1 to stop for 2.5 s and restart advertising."""
        if not self.on or not self._pulse_file:
            return False
        try:
            with open(self._pulse_file, 'w', encoding='ascii') as handle:
                handle.write(f'{time.time():.6f}\n')
            return True
        except OSError:
            return False

    def __exit__(self, *_):
        if self.process:
            self.process.terminate()
            self.process.wait()
        if self._pulse_file:
            try:
                os.unlink(self._pulse_file)
            except OSError:
                pass
            self._pulse_file = None
