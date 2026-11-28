# Log-Examiner 1.0

A small Log analyzer
# Details

Created By: Will Stevens. Version: 1.0
# Log Examiner

Log Examiner 1.0 is a standalone Windows log viewer inspired by CMTrace. It opens CMTrace-format and plain-text logs, highlights errors and warnings, and follows new entries as they are written.

## Download

Download **Log Examiner.exe** from the [v1.0 release](../../releases/tag/v1.0) and double-click it. The app uses Windows Forms on .NET Framework and requires no installer.

Choose **Open log** or drag a file onto the window. **Live refresh** reads new entries as they arrive. Turn off **Follow tail** to inspect an earlier entry while the log continues to update.

## Features

- Highlight errors in red and warnings in amber.
- Filter by severity or an inclusive date range. Search messages and component names without matching case.
- Read the full text of multiline CMTrace entries in the details pane.
- Copy the selected message or export the visible entries to CSV.
- Switch between light and dark themes. The app remembers your choice.

Press **Ctrl+O** to open a log, **Ctrl+F** to focus search, or **F5** to reload the current file.

## Try the example

Open [Example.log](Example.log), a synthetic update log with 13 entries across two dates.

1. Select **Error** under **Type**, then select the **Installer** row to see the multiline failure.
2. Choose **Clear**, enable **From**, and set it to `2026-11-28` to show entries on or after that date.
3. Clear the filters again and search for `DEMO-104` to follow the update from discovery through successful installation.

Plain-text lines with an unrecognized severity appear as **Other**. Entries without a recognized timestamp are hidden when either date bound is enabled.

## Build from source

Save [LogExaminer.cs](LogExaminer.cs) and [LogExaminer.ico](LogExaminer.ico) in the same folder. Open PowerShell in that folder and run the following command on 64-bit Windows with the .NET Framework 4.x C# compiler available.

```powershell
& "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:winexe /platform:anycpu /optimize+ /win32icon:LogExaminer.ico '/out:Log Examiner.exe' /reference:System.Windows.Forms.dll /reference:System.Drawing.dll .\LogExaminer.cs
```

To build on 32-bit Windows, use `Framework` in place of `Framework64`. The compiler writes **Log Examiner.exe** to the current folder.
