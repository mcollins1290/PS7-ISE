# PowerShell 7 ISE

A lightweight, ISE-style script editor for **PowerShell 7** on Windows. Open a script, press **F5**, and see the output underneath. No setup, no extensions.

It always runs your scripts with the newest PowerShell 7 installed on your PC (stable releases are preferred over previews).

## Install

Download `PS7ISE-Setup-x.y.z.exe` from the [latest release](https://github.com/mcollins1290/PS7-ISE/releases/latest) and run it. It installs for your user only, with no admin prompt, and adds **PowerShell 7 ISE** to the Start Menu, so you can find it with Windows Search.

Requirements: Windows 10/11 x64, [PowerShell 7](https://aka.ms/powershell), and the [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0).

### Portable version (no install, no admin rights)

Download `PS7ISE-Portable-x.y.z-win-x64.zip` from the [latest release](https://github.com/mcollins1290/PS7-ISE/releases/latest), unzip it anywhere you can write to (Documents, a USB stick), and run `PS7ISE.exe`. It includes .NET, so you don't need to install anything except PowerShell 7. Settings are kept in `settings.json` next to the exe. **Help → Check for Updates** replaces the exe in place.

If you can't install PowerShell 7 the normal way, install **PowerShell** from the Microsoft Store (no admin rights needed). Or unzip the [PowerShell 7 zip](https://aka.ms/powershell-release?tag=stable) into a folder called `PowerShell` next to `PS7ISE.exe`. You can also pick any `pwsh.exe` with **Run → Choose PowerShell**.

### Updates

The app checks for new versions at startup (you can turn this off under **Help**). You can also check yourself with **Help → Check for Updates**. When an update is available, one click downloads it, installs it, and reopens the app.

## Features

- Tabs, each with its own script (New, Open, Save, Save As, Close), plus drag and drop of files onto the window
- PowerShell syntax highlighting, line numbers, Go to Line (Ctrl+G)
- **F5** runs the whole script; **F8** runs the selection, or the current line if nothing is selected
- The console pane shows output with colors for errors, warnings, verbose output and `Write-Host -ForegroundColor`
- A command box under the console for one-off commands (Up/Down for history, Shift+Enter for a new line)
- Variables and functions stay in the session between runs, like the ISE
- `Read-Host` and `Get-Credential` prompt you in a dialog
- Programs that ask questions while a script runs (for example `pscp`/`ssh` host keys and passwords, "Continue? (y/n)") can be answered: the box under the console becomes **Answer>**, so type the answer and press Enter. Ctrl+D sends "end of input".
- The status bar shows how long a script has been running, and the console notes when there has been no output for 20 seconds
- Like the ISE, the console ends with the `PS C:\...>` prompt when nothing is running, and the next command you run continues on that line
- **Unsaved tab recovery**: after a crash, a Windows restart or an update, your tabs come back with their unsaved changes. Copies are kept, unencrypted, in a `recovery` folder next to `settings.json` and deleted when you close the app normally.
- **Completion**: Tab (after text) or Ctrl+Space suggests commands, parameters, variables and file paths, in the editor and the command box. It's available when no script is running.
- **Syntax errors** are underlined in red as you type. Hover to see the message, or click the count in the status bar to go to the first one.
- **Find and replace**: Ctrl+F to find, Ctrl+H to replace, F3 / Shift+F3 for the next or previous match. Matches are highlighted, with options for case, whole words and regular expressions.
- **Comment / uncomment** the selected lines, or the current one, with Ctrl+/.
- **Recent files**: the last 10 are under File > Recent Files.
- **Command history** is kept when you close the app. It's stored unencrypted in `history.jsonl` next to `settings.json`. Commands that look like they contain a password are left out, as is any command you start with a space. Turn it off or clear it in the Edit menu.
- **Finished notification**: when something that ran for 10 seconds or more ends while you're in another window. Turn it off in the Run menu.
- **Stop** (Ctrl+Break) stops the running script; **Restart PowerShell** starts a fresh session
- Copy and paste in the editor, console and command box (right-click menus too); **Clear Console** with Ctrl+L or `cls`
- Zoom with Ctrl+mouse wheel or Ctrl +/-
- Light and dark themes, or follow the Windows setting (**View → Theme**)
- Optional "Edit with PowerShell 7 ISE" item in the right-click menu for `.ps1` files
- Reopens the files you had open last time

## Keyboard shortcuts

| Action | Keys |
| --- | --- |
| Run script / run selection | F5 / F8 |
| Stop | Ctrl+Break |
| New / Open / Save / Save As | Ctrl+N / Ctrl+O / Ctrl+S / Ctrl+Shift+S |
| Close tab | Ctrl+W (or middle-click the tab) |
| Find / Replace / Go to line | Ctrl+F / Ctrl+H / Ctrl+G |
| Comment / uncomment lines | Ctrl+/ |
| Clear console | Ctrl+L |
| Zoom in / out / reset | Ctrl+= / Ctrl+- / Ctrl+0 |

## Profiles

Your all-hosts profile (`Documents\PowerShell\profile.ps1`) is loaded. Console-only profiles (such as `Microsoft.PowerShell_profile.ps1`, which often loads PSReadLine) are not. For settings just for this editor, create `Documents\PowerShell\PS7ISE_profile.ps1`.

## Limitations

- No debugger (breakpoints/stepping) and no IntelliSense.
- Progress bars (`Write-Progress`) are not shown.
- Full-screen console programs (editors, `top`-style tools) don't display properly in the console pane. Run those in Windows Terminal.
- A question that a program prints to its normal output without ending the line (such as `set /p`) only appears once you answer it. Questions written to the console directly, like those from PuTTY tools and `ssh`, appear straight away.
- Confirmation prompts such as `-Confirm` fail rather than asking. Use `-Confirm:$false` or `-Force`.

## Settings

Settings are stored in `%APPDATA%\PS7ISE\settings.json` (portable version: `settings.json` next to the exe). To use a specific `pwsh.exe`, choose **Run → Choose PowerShell**.

## Building

Requires the .NET 10 SDK and [Inno Setup 6](https://jrsoftware.org/isinfo.php).

```powershell
./build.ps1                                   # builds dist\PS7ISE-Setup-<version>.exe and dist\PS7ISE-Portable-<version>-win-x64.zip
```

### Releasing a new version

1. Bump `<Version>` in `src/PS7ISE/PS7ISE.csproj`.
2. Commit your changes.
3. Run `./build.ps1 -Release -Notes "What changed"`. This tags the commit, pushes it, and publishes a GitHub release with the installer attached. Installed copies will offer the update.

## How it works

The app runs a `pwsh.exe` in the background and sends it your code. Inside `pwsh`, a small script ([Bootstrap.ps1](src/PS7ISE/Bootstrap.ps1)) runs each script in the global scope, merges all output streams, formats them the way the console does, and sends the results back. The editor is built with WPF and [AvalonEdit](https://github.com/icsharpcode/AvalonEdit).
