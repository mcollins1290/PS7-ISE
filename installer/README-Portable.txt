PowerShell 7 ISE - Portable
===========================

No installation and no admin rights needed.

1. Unzip this folder anywhere you can write to, for example Documents\PS7 ISE
   or a USB stick. (Don't put it in Program Files.)
2. Run PS7ISE.exe.

Everything the app needs, including .NET, is in PS7ISE.exe. Your settings are kept in
settings.json in this folder, so the whole folder can be moved or copied.

PowerShell 7
------------
The app runs your scripts with PowerShell 7 (pwsh.exe), which needs to be on the PC.
It uses the newest one it finds. If you can't install PowerShell 7 normally:
  - Install "PowerShell" from the Microsoft Store (no admin rights needed), or
  - Download the PowerShell 7 .zip from https://aka.ms/powershell-release?tag=stable,
    unzip it into a folder called "PowerShell" next to PS7ISE.exe, and the app will find it.
You can also choose a specific pwsh.exe with Run > Choose PowerShell.

Updates
-------
Help > Check for Updates downloads the new version and replaces PS7ISE.exe in this
folder. The app checks for updates at startup too (you can turn that off in the Help menu).

Keep the file PS7ISE.portable next to PS7ISE.exe: it tells the app to run in portable mode.

More information: https://github.com/mcollins1290/PS7-ISE
