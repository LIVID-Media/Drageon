# Changelog

## 1.2.0

- Compress the portable build by default and publish to a versioned directory. Use `-Uncompressed` for comparison builds.
- Select PHP per project for Apache, Nginx and project PowerShell sessions. Keep shared package versions unchanged.
- Display PHP overrides on the localhost project cards and mark the default PHP version in Components.
- Combine the project display name, PHP, database assignment and PowerShell variables under the project settings gear.
- Restore the previous navigation spacing, color palette and footer and fix search field clipping.
- Search projects with Ctrl+F and clear the filter with Esc.
- Open php.ini settings from the dashboard and apply validated presets.
- Align headers, actions and status messages across all ten modules and improve small-window layouts.

## 1.1.5

- Load native WPF libraries directly from `app/runtime/`. The only file at the top level is `Drageon.exe`. No DLL search path changes or temporary extraction are needed.
- Rotate Drageon runtime and captured process logs at 5 MiB by default, keeping three files per log including the active file.
- Add on-demand storage usage and confirmed cleanup of stale package downloads and extraction folders.
- Optionally remove expired test messages and attachments at startup. Retention is disabled by default.
- Add per-job time limits and report timeouts in the job result and log.
- Diagnose occupied IPv4 ports with process names and PIDs where available and suggest alternative ports in Settings.

## 1.1.4

- Cache mail summaries, load message bodies on selection and share overlapping inbox scans.
- Batch application and process logs, bound the UI queue and flush on errors and shutdown.
- Stream cron output to portable files, show the last 256 KiB asynchronously and clean up cancelled jobs.
- Schedule checks at minute boundaries and reuse unchanged cron configuration.
- Ship native WPF libraries alongside the executable to avoid bundle extraction. Keep the five DLLs with Drageon.exe.
- Stop publishing Windows Jump List tasks and exclude file and folder selections from recent items. Tray commands remain available.
- Add an optional `-Compact` build and local performance regression tests.

## 1.1.3

- Fixed the tray tooltip to display the app name.
- Mail notifications now open the app and select the corresponding message.
- Cron job notifications now open the Cron Jobs page.

## 1.1.2

This release fixes a database recovery issue and updates some default packages.

- Simplified database recovery backup names and cleaned up temporary files after successful restores.
- Automatically refresh the backup list after restoration.
- Updated default Apache, cURL, Node.js, and PHP packages, including PHP 8.5.12 and 8.4.27 with fixes for the [PHP2Shell vulnerabilities](https://www.php.net/index.php#2026-10-21-1).

## 1.1.1

This release improves snapshot and staging reliability and usability.

- Added validated, compact ZIP snapshots that preserve symbolic links and junctions with memory-efficient processing.
- Improved restore safeguards and recovery for project files, databases, virtual hosts, and metadata.
- Made staging cleanup safer with ownership checks and removal of resources created by the staging instance.
- Added persistent progress, automatic list refresh, clearer localized dialogs, and shorter backup names.

## 1.1.0

This release adds portable database backup, project snapshot, restore, and local staging workflows while keeping project discovery filesystem-based.

- Added database backups for one, multiple, or all user databases of the active MySQL or MariaDB version, including explicit restore targets and backup deletion.
- Added encrypted, portable database credentials to the version-specific MySQL and MariaDB component settings.
- Added project snapshots with optional database, project metadata, and virtual-host data. Files, dotfiles, empty directories, symbolic links, directory links, and junctions are preserved without dereferencing external targets.
- Added snapshot restore with an optional safety snapshot of the current project state before replacement.
- Added local staging creation with portable project copies, link-aware paths, optional database and virtual-host copies, numbered suggestions for multiple staging instances, and complete staging cleanup.
- Kept `www/` as the sole source of existing projects. `app/config/projects.json` now stores only explicitly configured metadata such as display name, favorite state, database, URL, virtual host, and staging relationship.
- Added optional project assignments to virtual hosts and automatic metadata updates when a virtual host is changed or removed.
- Reworked the Projects and Database Backups interfaces with compact icon actions, clearer project hierarchy, localized date formatting, and expanded multilingual help.

## 1.0.1

This release focuses on lower idle memory usage and several usability improvements.

- Significantly reduced idle memory usage by releasing inactive views and optimizing UI rendering.
- Reworked tray integration and main-window lifecycle to free resources while Drageon runs in the background.
- Improved component-list virtualization to reduce memory usage on the Packages page.
- Restored automatic loading of virtual hosts when opening the page.
- Extended log search to include timestamps and component names.
- Sorted the log component filter alphabetically and limited it to components with available log entries.
