<div align="center">

# Porta

**Drag files between Windows and your SSH server.**

[한국어](docs/ko.md) · [日本語](docs/ja.md) · [简体中文](docs/zh-Hans.md) · [繁體中文](docs/zh-Hant.md) · [Español](docs/es.md) · [Português](docs/pt-BR.md) · [Deutsch](docs/de.md) · [Français](docs/fr.md)

<img src="assets/porta.gif" width="100%" alt="Porta demo. Connect to a favorite, drag a PDF into a remote folder, then drag a video back to Windows.">

<a href="https://github.com/felix9698/porta-sftp/releases/latest/download/Porta.exe"><img src="assets/download.svg" width="310" alt="Download Porta.exe for Windows x64"></a>

[Latest release](https://github.com/felix9698/porta-sftp/releases/latest) · [SHA-256 checksum](https://github.com/felix9698/porta-sftp/releases/latest/download/Porta.exe.sha256) · [MIT license](LICENSE)

</div>

## From your desktop to a remote folder

Porta is a small Windows SFTP client for a home server, a Tailscale device, or a remote workstation. Browse the folder tree, find a file by name, and drag it straight into File Explorer. One executable includes the runtime and nine interface languages.

### 1 &nbsp; Connect once

<img align="right" src="assets/connect.png" width="46%" alt="Connection form with a saved Design studio favorite and the language selector">

[Download Porta.exe](https://github.com/felix9698/porta-sftp/releases/latest/download/Porta.exe) and open it as your regular Windows user.

Enter the **host**, **port** (usually 22), **username**, and **password**. Try a LAN IP, a reachable Tailscale name, or a public hostname.

Check the **SHA256 host key fingerprint** with the server administrator before accepting a new key.

Choose **Add to favorites** and give the computer a nickname. Saving the password is optional. When saved, the arrow next to the favorite connects in one click.

<br clear="both">

### 2 &nbsp; Drag in. Drag out.

| What you want to do | How to do it |
| :--- | :--- |
| **↑ Upload** a file or folder | Open the destination in Porta. Drop your selection anywhere in the file browser. |
| **↓ Download** files | Select one or more remote files. Drag them into a folder in File Explorer. |
| **↓ Download** a whole folder | Select the remote folder, click **Download**, then choose a local destination. |
| Find a file | Search the current folder, sort by type, size, or date, or turn on **Show hidden files**. |

### 3 &nbsp; Watch the transfer

<img src="assets/transfer.png" width="100%" alt="Remote file browser showing the folder tree, file types, sizes, modification dates and a video download in progress">

**Queue another batch** with Upload or Download. The bottom bar shows progress, speed and an estimated time remaining for longer transfers. Cancel stops the current batch and clears the queue. Completed files stay in place.

> [!TIP]
> Use the globe menu to switch languages without disconnecting. Porta remembers your choice on this Windows account. Choose **Use Windows display language** to follow Windows again.

## Shortcuts

| <kbd>Ctrl</kbd> + <kbd>L</kbd> | <kbd>Ctrl</kbd> + <kbd>F</kbd> | <kbd>Alt</kbd> + <kbd>←</kbd> | <kbd>Backspace</kbd> | <kbd>F5</kbd> | <kbd>F1</kbd> |
| :---: | :---: | :---: | :---: | :---: | :---: |
| Enter path | Find | Back | Parent folder | Refresh | Help |

## Before you connect

<details>
<summary><strong>Which servers can I use?</strong></summary>

The server must be reachable and allow SFTP with SSH password authentication. Porta accepts an address you enter. For Tailscale, connect both devices to your network first. Key-only login, interactive MFA and automatic device discovery are outside this release.

</details>

<details>
<summary><strong>Where are my favorites and passwords stored?</strong></summary>

Porta keeps favorites, host key fingerprints and language preference in <code>%LOCALAPPDATA%\Porta\settings.json</code>. Password saving is off by default. Saved passwords use Windows DPAPI under the current user account. Keep this file private.

If the server key changes, Porta blocks the connection. Verify the change with the administrator before removing the old entry under <strong>Host keys</strong>.

</details>

<details>
<summary><strong>What happens to duplicates or interrupted transfers?</strong></summary>

Uploads and button downloads add a number to duplicate names. When you drag files out, Explorer handles conflicts. Folder transfers skip links and special files. Windows filename restrictions apply to downloads.

A lost connection can leave a partial file. Reconnect and start the interrupted transfer again. Automatic resume is not supported.

</details>

<details>
<summary><strong>How do I check the Windows download?</strong></summary>

This build is unsigned. Download from the [official releases](https://github.com/felix9698/porta-sftp/releases) and compare the published checksum with the output of this PowerShell command from your download folder.

```powershell
Get-FileHash -Algorithm SHA256 .\Porta.exe
```

For drag and drop, run Porta and Explorer at the same privilege level. Use a standard local folder or the Download button if a target does not accept virtual files.

</details>

---

[Report a problem](https://github.com/felix9698/porta-sftp/issues) · [Build and test](src/BUILD.md) · [Third-party notices](src/ThirdPartyNotices.txt)

When reporting an issue, please redact hostnames, usernames, paths, and credentials.
