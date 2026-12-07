# Plugins, store and themes

[简体中文](Plugins-Store-and-Themes) · English

Since v2.7.4, nekodrop's features beyond AirDrop are **modules you can add or remove**. Leaving out what you don't use keeps the app simpler and lighter.

- **New install**: only AirDrop and the radar view are on.
- **Upgrade from an older version**: whatever you had on stays on.

## Adding built-in modules

1. Open **Settings → Plugins**.
2. Click **Add** on the modules you want (or **Remove** on ones you don't). You can choose several at once.
3. Click **Apply changes** and say Yes to the Windows administrator prompt. nekodrop restarts itself.

Built-in modules come with the installer, so there's nothing extra to download.

| Module | What it does | After adding it |
|---|---|---|
| Mutual Transmission Alliance | Share with OPPO, OnePlus, realme and other Android phones | Turn on **Enable Android Share** in Settings → Sharing & relay |
| Xiaomi Share | Share with Xiaomi and Redmi phones | Turn on its switch, and sign in to your Xiaomi account in Settings → Accounts |
| Quick Share | Share with Android phones that have Quick Share | Turn on its switch |
| Huawei Share | Share with Huawei and HarmonyOS devices | Turn on its switch |
| LocalSend | Share with devices running LocalSend | Turn on its switch |
| Relay between protocols | Pass received files on to another device by rule | Turn relay on and add rules |
| Clash TUN switching | With a proxy in TUN mode, its outbound interface follows nekodrop's Wi-Fi | Nothing |
| Theme manager | Change themes and import custom ones | Pick a theme in Settings → General |
| Drag float window | Appears at the screen edge while you drag files; drop on it to send | Check it's on in Settings → General |
| Finder-style window | A window just like the Mac's AirDrop | Turn on "Completely like Finder" in Settings → General |
| Radar / List / Grid view | Three ways to show nearby devices | With two or more, the panel can switch between them; at least one stays |

Settings for modules you haven't added don't appear. For the protocols, see [Android and LocalSend](Android-and-LocalSend-en); for the floating and Finder-style windows, see [Sending and receiving](Sending-and-Receiving-en).

## The store: modules and themes by other people

**Settings → Store** installs modules and themes made by others (themes since v2.7.7). The official store is just getting started and may still be empty. Submissions are welcome.

| Source | Reviewed? | How to install |
|---|---|---|
| The official store, [nekodrop-store](https://github.com/zheznanohana/nekodrop-store) | Reviewed by the maintainer, with a signed list | Install it right in the store |
| Someone's GitHub repository | **Not reviewed** | Enter `owner/repo` under **Module sources** |
| A `.nekoplugin` file | **Not reviewed** | Click **Install from file…** |

Install unreviewed modules only from people you trust.

### Updating and uninstalling third-party modules

Since v2.8.2:

- **Update**: in **Settings → Plugins**, a module with a newer version shows **Update to …**. **Update all** does them together with one administrator prompt. Settings and data are kept. Updates come only from the official store or the module's original source; a module installed from a file can also be updated from a source you added.
- **Installing twice**: if a module is already installed, nekodrop tells you whether the file is an update, the same version or an older one, and you decide.
- **Uninstall**: click **Uninstall** to delete the module's files, settings, data and firewall rules together. Files you received stay.

### What third-party modules can do

Third-party modules run in a Windows sandbox (AppContainer) and can use only the permissions they ask for. Before installing, nekodrop lists those permissions and any ports to open. Examples are using the local network or the internet, sending or receiving files, showing notifications or pop-up windows, opening web addresses, reading or writing clipboard text, using Bluetooth, switching Wi-Fi and connecting to other programs on the PC. After installing, you can turn off most permissions one by one in **Settings → Plugins**.

Anything a module didn't ask for is blocked. It can't read your files freely either: only its own folder, the save folder if it receives files, and folders you pick for it. Passwords and other secrets in a module's settings are encrypted by Windows.

## Themes

Add **Theme manager**, then choose a theme in **Settings → General**. Nine come built in: Same as Windows, Colourful, Blue, Indigo, Teal, Rose, Ink manga, Comic, macOS Glass.

**To install a theme someone made** (a `.nekotheme` file), do any of these:

- drop it into Settings → General, which installs and applies it right away;
- drop it on the main panel or the Finder-style window, which asks first;
- click **Import theme…** in Settings → General.

Click **Remove theme** to get rid of one. Themes are kept in `%LocalAppData%\nekodrop\themes\`; **Themes folder** opens it.

## Making your own

- Modules: the [module guide](https://github.com/zheznanohana/nekodrop/blob/main/docs/MODULE-GUIDE.md) starts from a sample; the full reference is [PLUGINS.md](https://github.com/zheznanohana/nekodrop/blob/main/docs/PLUGINS.md).
- Themes: [THEMES.md](https://github.com/zheznanohana/nekodrop/blob/main/docs/THEMES.md).
- Submitting a module: click **Submit to the store…** in Settings → Store. It opens a submission page on GitHub, and the module is listed once the maintainer has reviewed it.
