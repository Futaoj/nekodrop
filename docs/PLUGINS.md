# nekodrop plugins

nekodrop's core is AirDrop and what belongs to it (the radio, AWDL, Apple ID,
the Explorer menu, Wi-Fi). Everything else is optional: chosen in Setup and
changed later in **Settings → Plugins**. Third parties can add share protocols
as `.nekoplugin` files.

中文概要：AirDrop 及其附属组件是核心，其余都是可选模块，安装时选择，之后在「设置 → 插件」里加装或卸掉。第三方插件打包成 `.nekoplugin` 文件（zip + `plugin.json`），以独立进程运行，用下面的 JSON 行协议和 nekodrop 通信。

## Kinds of plugins

| | Where it comes from | How it runs |
|---|---|---|
| First-party modules (Quick Share, Huawei Share, Xiaomi Share, LocalSend, MTA, relay, Clash, themes, device views, drag float window, Finder-style window) | Built into nekodrop. Modules with files (Quick Share, Huawei Share, Clash) are release assets `nekodrop-<version>-<module>.zip`, downloaded by Setup or the store and checked against the SHA-256 built into this version | In nekodrop, or as nekodrop's own workers |
| Third-party plugins | A `.nekoplugin` file, installed from the store ("Install from file…") or by double-clicking it | Their own process, on the bridge protocol below |

Store categories (Setup's component page uses the same groups):
`ui` Interface, `protocol` Protocols, `account` Accounts, `integration` Integrations, `tool` Tools.

## Package

A `.nekoplugin` is a zip. At its root:

```
plugin.json      the manifest
bridge.py        the entry (or an .exe)
...              anything else the plugin needs
```

`scripts\pack-plugin.ps1 <folder>` makes one. The sample in
[`docs/plugins/folder-drop`](plugins/folder-drop) is a complete plugin that
needs no network: start from it.

### plugin.json

```json
{
  "id": "org.example.myshare",
  "name": { "en": "My Share", "zh": "我的互传" },
  "description": { "en": "…", "zh": "…" },
  "version": "1.0.0",
  "kind": "transport",
  "category": "protocol",
  "minNekodrop": "2.7.5",
  "entry": { "type": "python", "script": "bridge.py", "args": [] },
  "permissions": ["lan", "receive-files"],
  "firewall": ["tcp:49152-49160", "udp:5683"],
  "requires": [],
  "publisher": "Example",
  "homepage": "https://example.org"
}
```

| Field | Rules |
|---|---|
| `id` | 3–64 characters of `a-z 0-9 . -`, reverse-DNS style. The install folder is named after it. |
| `name`, `description` | A string, or texts by language (`en`, `zh`, `zh-Hant`, `ja`, `ko`, `fr`, `es`). English is the fallback. |
| `version`, `minNekodrop` | `1.2` to `1.2.3.4`. A plugin is not loaded by an older nekodrop. |
| `kind` | `transport` (a share protocol). Other kinds are reserved. |
| `category` | One of the store categories; `protocol` when left out. |
| `entry.type` | `python`: `entry.script` runs in nekodrop's bundled Python 3.12 (`python -I -X utf8 -u`). `exe`: `entry.program` is started directly. The file must be inside the package. |
| `entry.args` | Extra arguments, placed before nekodrop's own. |
| `permissions` | Shown to the user before installing. Informational for now. |
| `firewall` | Up to 8 `tcp:` / `udp:` ports or ranges, 1024–65535. For an `.exe` plugin the store adds inbound rules for that program, local subnet only, and removes them on uninstall. A Python plugin runs in nekodrop's Python, which already takes the local subnet. |
| `requires` | Ids of plugins it needs (reserved). |

`python -I` does not put the script's folder on `sys.path`: add it yourself
(`sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))`) if the plugin
has its own modules. Bundle pure-Python dependencies in the package.

## The bridge protocol

nekodrop starts the entry with:

```
--address <this PC's LAN IPv4> --name <device name> --folder <save folder> --prefix <subnet prefix length>
```

and restarts it when any of those change. It is started only while the plugin
is enabled and the PC has a LAN address. One JSON object per line, UTF-8:

**nekodrop → plugin (stdin)**

| `do` | Fields | Meaning |
|---|---|---|
| `look` | `on` | Discover devices (a panel is open) or stop. |
| `send` | `id`, `peer`, `files` | Send these paths to the device `peer`. `id` names this send in your `send` events. |
| `answer` | `id`, `accept` | The user's answer to your `asked`. |
| `cancel` | `id` | Cancel a send or a receive. |
| `quit` | | Exit. nekodrop kills the process a second later. |

**plugin → nekodrop (stdout)**

| `event` | Fields | Meaning |
|---|---|---|
| `peer` | `id`, `name`, `model` | A device to show, or an update to one. |
| `peer_gone` | `id` | The device left. |
| `asked` | `id`, `sender`, `model`, `files` (`[{name, type}]`), `total`, `waits` | Someone wants to send: nekodrop asks the user. |
| `incoming` | `id`, `done`, `total` | Receive progress in bytes. |
| `stored` | `id`, `names` | Done: these files are in the save folder you were given. |
| `lost` | `id`, `reason` | The receive ended without files (`declined`, `cancelled`, or a message). |
| `send` | `id`, `state` (`sending`, `sent`, `declined`, `cancelled`, `failed`), `done`, `total`, `reason` | Progress and result of a `send`. |

Write logs to stderr: they go to nekodrop's log, prefixed with the plugin id.

What nekodrop does to keep plugins apart:

* Ids you send are yours alone: nekodrop prefixes them (`plugin:<id>:…` for
  devices, `pluginreq:<id>:…` for requests) and takes the prefix off again in
  its commands, so a plugin never sees or affects another protocol's devices.
* Only the events above pass; anything else (AirDrop's own events among them)
  is dropped. `address` and `folder` fields are dropped too.
* Requests from plugins are never accepted automatically, remembered by name or
  relayed: the user answers each one.

## Installing, removing, trust

* The store shows the plugin's name, version, publisher, program, ports,
  permissions and SHA-256, then asks for administrator rights (UAC). The
  elevated step copies the file first, checks it against the SHA-256 the user
  saw, unpacks it only inside `{app}\plugins\<id>\` and adds the firewall rules.
* Uninstalling deletes the folder and its firewall rules. Turning a plugin off
  (a switch in the store) only stops it, without administrator rights.
* nekodrop restarts after an install or uninstall. It keeps the radio.
* Plugins are not signed or reviewed by nekodrop yet: the store says so. A plugin
  runs as the signed-in user with the user's rights. Install only plugins from
  sources you trust.

## Modules in Setup

Setup's component page and the store write the same `{app}\modules.json`
(`{"modules": ["quickshare", "radar", …]}`). Running the same version's setup
again shows the current choice; ticking adds a module, unticking removes it.
Updates keep the choice. An update over a version from before modules keeps
everything that version had.
