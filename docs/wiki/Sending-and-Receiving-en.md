# Sending and receiving

[简体中文](Sending-and-Receiving) · English

## Opening nekodrop

- Click the purple cat in the tray, or press the global shortcut (**Win+Shift+D** by default; change it in Settings → General → Global shortcut).
- The panel pops up at the bottom right and hides when you click elsewhere. Nearby devices show on the **Radar**. With the list or grid view added ([Settings → Plugins](Plugins-Store-and-Themes-en)), you can switch between them.

The tray icon follows what's happening: an amber exclamation mark when someone is waiting for your answer, and a teal arrow with progress while receiving. You can choose a colour or single-colour icon in Settings.

## iPhone / Mac → PC (receiving)

1. Make sure the AirDrop logo at the top left of the panel is coloured (receiving is on). Grey means receiving is off; click it and choose **Everyone**.
2. On the iPhone: Control Center → AirDrop → **Everyone for 10 Minutes**. (If the PC has an Apple ID identity, Contacts Only works too; see [Apple ID and Contacts Only](Apple-ID-Contacts-Only-en).)
3. On the iPhone, tap Share → AirDrop and pick your PC's name.
4. The PC shows a notification "XXX wants to AirDrop". Click **Accept** (or **Always accept** so that device isn't asked again).
5. Files go to `Downloads\nekodrop` by default; change it in Settings → General → Save received files to. Photo notifications include a large preview and **Copy to clipboard**.

**Who can send to me**: click the AirDrop logo at the top left and choose **Receiving Off**, **Contacts Only** (experimental) or **Everyone**, just like on an iPhone.

**Auto-accept**: Settings → Network has three levels: **Off** (ask every time), **Contacts** (your own devices and people in your contacts are accepted without asking; needs an Apple ID identity) and **Everyone** (accept from every device).

**Photo format**: under "Photo & video format" in Settings, choose **Compatible** (the iPhone converts to JPG / H.264 before sending) or **Original** (HEIC / HEVC). "Auto-create JPG for HEIC / Live Photos" is on by default. To keep the original creation and modification times of received files, turn on "Preserve original file timestamps" (off by default).

**Received text**: "Auto-copy received text to clipboard" in Settings → Network is off by default. Turn it on to paste received text straight away.

**Trusted devices**: devices you chose **Always accept** for are listed under "Always accept from" in Settings, where you can remove them.

## PC → iPhone / Mac (sending)

Any of these:

- In File Explorer, **right-click a file → Send with nekodrop** (in the Windows 11 top-level menu, the classic menu and "Send to"), then pick a device.
- Select files in File Explorer and press **Win+Shift+D**.
- Use the Windows **Share** panel and choose nekodrop.
- Open the main panel, drag files in (or click **+ Add files**), then click a device on the radar; or drop files straight onto a device.
- Click **Paste** in the main panel or press **Ctrl+V** to send copied files, a screenshot, a web address or text. nekodrop reads the clipboard only when you paste.
- Use the **floating drop window** (below).

![The send window (Chinese interface shown)](https://raw.githubusercontent.com/zheznanohana/nekodrop/main/docs/screenshots/send.png)

The receiver should have its screen on and unlocked, AirDrop on, and be near the PC.

### Web links, text and web images

- **Links**: AirDrop, LocalSend and Quick Share devices get a real link; Android Share (MTA) and Huawei devices get a `.txt` file. A link sent together with files also becomes a `.txt`.
- **Text**: pasted text is sent as a `.txt` file.
- **Web images**: an image dragged out of a browser is sent as the image, not as a link.

### Floating drop window

Add **Drag float window** in **Settings → Plugins**, then check that "Show floating drop window when dragging files" is on in Settings → General. When you drag files or links from the desktop, File Explorer or a browser, a small window appears at the edge of the screen:

- drop on a device to send right away;
- drop on the staging area, then pick several devices to send to at once;
- it sits on the right by default; you can move it anywhere or pin it on top.

### Default send devices

If you often send to the same device, **right-click it → Set as default send device** in the main panel or the floating window. You can set several. Sending from the right-click menu, the shortcut or the floating bar then goes straight to them. If a device isn't around yet, nekodrop waits about 12 seconds.

### Finder-style window

If you like the Mac's AirDrop window, add **Finder-style window**, then turn on "Completely like Finder" in Settings → General. It replaces the small panel.

## Good to know when sending

**Cancelling a transfer**: click the device icon once while it's transferring; it turns into a red cross saying "Click again to cancel". Click again to cancel.

**What can't be sent**: folders can't be sent directly (zip them first), and two files with the same name can't be sent together. Any other regular file can be sent; there's no extension blacklist. See [File types](https://github.com/zheznanohana/nekodrop/blob/main/docs/FILE-TYPES.md).

## Differences in On-demand mode

If you use **Take the card when sharing** (or your card supports On demand only):

- The radar shows "On standby: the card is taken briefly when you send".
- Opening the main window or expanding the floating drop window also takes the card and starts looking for devices.
- When you send, nekodrop takes the card first, then looks for devices. **Windows loses Wi-Fi during this time.**
- When an iPhone nearby opens the AirDrop share sheet, the PC notices over Bluetooth and takes the card too, so the iPhone can see you.
- After a transfer, once it's idle for a while (90 seconds by default), the card goes back to Windows.

See [Modes](Modes-Concurrent-vs-On-Demand-en).

## History

The main panel shows **Received** and **Sent**; **All history** lets you search, resend, copy links or open files. Clearing history doesn't delete saved files.
