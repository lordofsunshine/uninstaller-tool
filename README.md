<div align="center">

# 🤳 Uninstaller Tool

<img alt="Uninstaller Tool banner" src="https://i.postimg.cc/VL6RQQ1p/image.png">

**A Windows uninstaller with leftover scanning. Nothing unnecessary, just a lightweight program.**

[Русская версия](README.ru.md)

</div>

> [!CAUTION]
> **Attention!** The program, written in Python, is no longer supported. I left it on GitHub, but from now on only the C# version is supported. You are downloading an application written in C#.

## Download

The program supports operating systems from Windows XP through Windows 11. Make sure you meet the requirements below so that the program can run on your system.

<details>
<summary><strong>🔶 Windows 10 / Windows 11</strong></summary>

[Download for Windows 10 / Windows 11](https://github.com/lordofsunshine/uninstaller-tool/releases/download/v.1.1.0/UninstallerTool-Setup-1.1.0-Windows10-11-x64.exe)

### Requirements

- **Architecture:** x64 ONLY
- **.NET Framework:** 4.8+
- **Target framework:** `net48`
- **Setup compiler:** Inno Setup 6.3+

❕ - All features are available, including Microsoft Store. On other, older operating systems (though not in our hearts), some features may be unavailable (they are simply limited).

</details>

<details>
<summary><strong>🔶 Windows 7 / Windows 8 / Windows 8.1</strong></summary>

[Download for Windows 7 / Windows 8 / Windows 8.1](https://github.com/lordofsunshine/uninstaller-tool/releases/download/v.1.1.0/UninstallerTool-Setup-1.1.0-Windows7-8-8.1.exe)

### Requirements

- **Architecture:** x86 and x64 (AnyCPU)
- **.NET Framework:** 4.6.1+
- **Target framework:** `net461`
- **Setup compiler:** Inno Setup 6

❕ - .NET Framework 4.6.1 is the last version that supports Windows 8 RTM.<br>
❕ - Microsoft Store: on Windows 8/8.1, availability depends on the PowerShell Appx module; it is unavailable on Windows 7.

</details>

<details>
<summary><strong>🔶 Windows XP SP3 / Windows Vista SP1+</strong></summary>

[Download for Windows XP / Windows Vista](https://github.com/lordofsunshine/uninstaller-tool/releases/download/v.1.1.0/UninstallerTool-Setup-1.1.0-WindowsXP-Vista.exe)

- **Architecture:** x86 and x64
- **.NET Framework:** 4.0 + KB2468871
- **Target framework:** `net40`
- **Setup compiler:** Inno Setup 5.6.1

### Target machine requirements

1. **Windows XP SP3** or **Windows Vista SP1+**.
2. **.NET Framework 4.0 Full**.
3. **KB2468871** - .NET Framework 4 update that adds support for Portable Class Library.

❕ - Microsoft Store apps are not available on XP/Vista.<br>
❕ - WPF usually works without hardware acceleration.<br>
❕ - Vista RTM without SP1 is rejected by the installer.<br>
❕ - Windows XP x64 is detected as version 5.2 and is supported.

</details>

List of Changes in v1.1.0:
1. Removed the automatic search for executable files by name in other folders. The application now launches an executable only from the explicitly specified full path.
2. Improved protection against PowerShell command tampering and code injection. Command parameters are now validated before execution.
3. Added validation of Microsoft Store application IDs and data loaded from the cache.
4. Changed the installation location for the application that requires administrator privileges. It is now installed in Program Files, and installation requires administrator permissions.
5. Added signature and publisher metadata checks for uninstaller executables. The separate confirmation window for unverified signatures has been removed.
6. Improved checks for symbolic links and other special file system entries. If a security check fails, the application no longer automatically treats the path as safe.
7. Expanded the list of protected system folders to prevent accidental deletion.
8. Improved the search for files and folders left behind after uninstalling applications. Matching rules are now stricter to prevent files belonging to other applications from being selected.
9. Added checks to determine whether discovered folders and registry entries belong to other installed applications.
10. Fixed error handling for file deletion operations that are scheduled for later completion. Failed deletion attempts are no longer reported as successful.
11. Improved uninstall reports. Errors occurring during both regular and delayed deletion operations are now included in the final results.
12. Changed the way the application waits for an uninstaller to finish. The process is now asynchronous, preventing the user interface from freezing.
13. Added cancellation support throughout the entire uninstall process.
14. Added execution time limits for uninstallers to prevent unresponsive applications from blocking the uninstall process indefinitely.
15. Improved timeout handling. The application no longer terminates all child processes indiscriminately and now protects Windows Installer from forced termination.
16. Added Windows Job Objects as a more reliable way to track child processes, with an alternative mechanism for older systems.
17. Added separate handling for common Windows Installer error codes and statuses, including cases where an application has already been uninstalled, an operation has been cancelled, or the installer is busy.
18. Added automatic retry attempts when Windows Installer is temporarily busy with another operation.
19. Removed the automatic switch from silent uninstall to regular uninstall without user control.
20. Improved installer type detection. The application now supports MSI, Inno Setup, NSIS, InstallShield, Burn, Squirrel, and ClickOnce.
21. Uninstaller command-line arguments are now selected based on the installer type. The universal parameter that might not be supported by a particular application has been removed.
22. A working directory is now specified when launching uninstallers, which is necessary for some older applications.
23. The application now attempts to close a process normally before forcibly terminating it.
24. Added protection against terminating the application's own process. Attempts to uninstall the application currently performing the cleanup are also blocked.
25. Added support for managing related Windows services to prevent them from interfering with file deletion.
26. Added Windows Restart Manager support to identify applications that are locking files scheduled for deletion.
27. Improved application list filtering. Updates, patches, special entries, and system components are now excluded.
28. Added additional exclusions for system and non-removable Microsoft Store applications.
29. Fixed handling of different Windows Registry views. The appropriate registry view is now stored and used when exporting and deleting registry entries.
30. Improved access error handling when creating registry backups, ensuring that a problem with one entry does not interrupt the entire operation.
31. Standard Windows Registry methods are now used to delete registry subkeys wherever it is safe to do so.
32. The installation location of an application is now taken into account when searching for leftover files and folders.
33. Registry scanning is no longer automatically skipped when the folder search exceeds its time limit, provided the required registry data is already available.
34. Improved how the available search time is distributed between applications, ensuring that each application gets time to be checked for leftover files.
35. Fixed the application list loading sequence. The loading indicator now remains visible until Microsoft Store applications have finished loading.
36. Actions that could previously run simultaneously with application list loading are now disabled while loading is in progress.
37. Fixed the restoration of the normal user interface state after an unsuccessful uninstall operation.
38. Added protection against closing the leftover files search window while deletion is in progress.
39. Fixed the restoration of the main window position. The application now checks whether the saved position is within the boundaries of the available screens.
40. Added protection against running multiple instances of the application simultaneously.
41. Fixed the statistics refresh in the disk analysis window after folder size measurements are completed.
42. The disk analysis window now receives a more complete list of installed applications instead of only the applications matching the current search.
43. Fixed the display of application sizes for entries whose size information is already stored in the cache.
44. Added protection against saving incomplete folder size measurements as final results.
45. Files and folders are now enumerated incrementally wherever possible, reducing memory usage.
46. Improved how the application retrieves the paths of running processes. A more suitable Windows mechanism is now used, with a fallback option when necessary.
47. Switched child process tracking to Windows Job Objects. This also reduces the need to repeatedly scan the entire process list.
48. Reduced the overhead caused by repeatedly scanning the process tree.
49. Improved the handling of the application size cache and Microsoft Store cache. Cache data is now saved more safely without using the same temporary file for different operations.
50. Changed the way the size cache is saved. The previous cache file is no longer deleted before the replacement file is ready.
51. Fixed the location of the winxp-vista folder in the project directory structure.
52. Added the use of standard Windows methods for retrieving system paths, including compatibility with older Windows versions.
53. Added checks for missing environment variables. The application now generates safe absolute paths instead of accidentally using the current working directory.
54. Updated the Windows 10 and 11 documentation to specify that Inno Setup version 6.3 or later is required.
55. Fixed the build scripts. Compiler output is no longer suppressed, making error messages available for troubleshooting.
56. Moved the application version number into a shared VERSION file to avoid duplicating it across different project and build files.
57. Updated .gitignore to exclude standard Visual Studio temporary files and folders that should not be included in the repository.
58. Added an automated build for all three application versions and test execution through GitHub Actions.
59. Fixed the defaultYes parameter in the confirmation dialog. It is now used as intended or removed from calls where it is unnecessary.
60. Added checks for the source and location of uninstall commands stored in the Registry. The separate trust confirmation window was removed: validation is now performed automatically and programs with an unverifiable uninstaller are skipped.
61. Improved protection against deletion through symbolic links and other special file system entries. However, the possibility of a path being changed between the security check and the deletion operation has not been completely eliminated.
62. Added secure storage for registry backups and a registry restoration feature. The completeness of backups for all data types still needs to be verified on Windows.
63. Added a separate temporary directory for tests. However, complete isolation of all Registry and file system operations still needs to be verified on Windows.
64. Moved the main process checks and service shutdown operations out of the user interface. The performance of the remaining background operations still needs to be tested on Windows.
65. Improved uninstall result handling. Integration tests that verify the actual removal of an application through the Windows Registry are still needed to ensure accurate results.
66. Regular and silent uninstall commands are now generated separately. Entries containing only QuietUninstallString still need to be tested with actual applications.
67. Reworked command-line argument parsing and quotation mark handling. Compatibility with unusual command strings used by third-party uninstallers still needs to be tested on Windows.
68. Added checks for process paths and creation times before performing actions on running processes. However, completely preventing issues caused by process ID reuse also requires checking the process through an open process handle.
69. Improved registry backup and restoration using reg.exe. Correct handling of non-standard registry data types still needs to be verified on a test Windows system.
70. Reduced the number of repeated Registry scans when collecting application information. However, some execution paths still perform additional scans.
71. Improved the updating of Registry snapshots and application information during the uninstall process. A complete comparison of the system state before and after uninstalling an application has not yet been implemented.
72. Improved the matching of application names against Registry entries. Additional name and path checks have been introduced, but recognizing every possible application name variation still requires further work.
73. Expanded the list of safe folders searched for leftover files. A complete scan of all user and system directories is intentionally not performed to avoid incorrectly identifying files belonging to other applications.
74. Added support for Windows services and the detection of processes that lock files. Scheduled tasks, COM registrations, file associations, and firewall rules are not yet fully covered.
75. Added loading cancellation and improved loading lifecycle management. The application's behavior during repeated consecutive refresh operations still needs to be tested.
76. Improved subscription management for changes to list items to prevent unnecessary objects from accumulating. Long-term memory usage still needs to be monitored to confirm the results.
77. Reduced the number of repeated state updates when selecting multiple applications at once. Performance with very large application lists still needs to be tested.
78. Improved the display of file lists in the preview window. Virtualization performance with lists containing tens of thousands of items has not yet been tested.
79. Reworked application icon loading and processing. The use of system APIs and performance when handling large numbers of icons still require additional testing.
80. Reworked file enumeration when searching for the largest files and folders. Memory usage when scanning directories containing millions of files still needs to be evaluated through stress testing.
81. Reduced the amount of intermediate data stored when searching for the largest files and folders. The mechanism used to limit the number of search results still needs to be tested with large data sets.
82. Improved the safety of the size cache and introduced atomic saving. However, changes in nested folders do not always trigger an update of the cached folder sizes.
83. Reduced repeated access to the process tree when collecting memory usage statistics. Full caching of this information still requires additional performance testing.
84. Reduced repeated Registry scanning, although additional scans may still occur in certain situations.
85. Updated the logging mechanism. The efficiency of grouped log writing has not yet been confirmed through performance measurements.
86. Reworked the application icon cache. Strict size limits and automatic cleanup of icons that have not been used for a long time still require separate testing.
87. Applied the changes to all three target projects while taking Windows XP and Vista compatibility into account. Builds and actual operation on these older Windows versions have not yet been tested.
88. Improved Windows path normalization, including the handling of long file and folder names. Correct comparison of short 8.3-format paths still needs to be tested directly on Windows.
89. Added tests for several new scenarios. Full testing of symbolic link handling, administrator privileges, process management, and user interface behavior still needs to be performed in CI on actual Windows systems.
90. The existing test runner has been retained and supplemented with a separate temporary directory for test data.
91. Added an automatic update check. The application compares its version with the latest GitHub release and shows a notification with a download button when a newer version is available.
92. Removed the extra confirmation window for uninstall commands stored in the Registry. The command path and its location are now validated automatically.
93. The leftover cleanup window is no longer opened when nothing was found after uninstalling, and it closes automatically after a successful cleanup.
94. Removed the informational banner from the file preview window.
95. Fixed the title bar of windows in dark mode. The main window and dialogs now use a dark title bar that matches the dark theme.

## Features

- [x] **List of all installed programs** - View all programs installed on your system.
- [x] **Program search and filtering** - Quickly find the programs you need. [See what it looks like](https://i.postimg.cc/8z5SHpSh/image.png)
- [x] **Uninstall selected programs** - Uninstall several programs at once.
- [x] **Silent uninstallation mode** - The program uninstalls programs automatically, without requiring your intervention.
- [x] **Detect and remove leftover files** - Clean up files left behind after uninstallation.
- [x] **Detailed program information** - View program sizes and details (publisher, installation date, version, location, and uninstall command). [See what it looks like](https://i.postimg.cc/zXdm3sg7/image.png)
- [x] **Disk usage analysis** - See which programs take up the most space on your drive. [See what it looks like](https://i.postimg.cc/2jwMXsTX/image.png)
- [x] **File preview** - See which files will be deleted. [See what it looks like](https://i.postimg.cc/V6FGpt94/image.png)
- [x] **Responsive interface** - The program works at any screen size.
