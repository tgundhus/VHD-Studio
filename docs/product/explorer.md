# Explorer actions

In **Options**, choose the **Default Explorer action (double-click)** separately for VHD/VHDX
and ISO files. VHD/VHDX share one setting:

- **Open in VHD Studio** opens the application's main window with the image selected.
- **Attach** uses the existing service attach operation.
- **Attach (read-only)** uses the service's read-only attach operation, including refusal to
  replay a pending VHDX log.
- **Maintenance…** opens the maintenance window; no maintenance operation runs automatically.
- **Windows default** restores Windows' Mount action when VHD Studio owns the current default.
  An existing default belonging to another application is preserved.

ISO has its own **Open in VHD Studio**, **Attach (read-only)** and **Windows default** choices.
With the Open task selected on a fresh install, setup makes **Open in VHD Studio** the
initial action for the Windows handler if it has no default or still uses Mount. Setup
preserves other applications' file associations and default commands for `.vhd`, `.vhdx`
and `.iso`. Old `VhdAttachFile` associations for `.vhd` and `.vhdx` migrate to
`Windows.VhdFile`. Upgrades retain the selected Explorer actions even when you change
the install directory. Before stopping the previous service, setup verifies its exact
path against the prior installation's recorded location.
Uninstall checks and removes VHD Studio-owned default verbs for VHD/VHDX and ISO independently
of the initial Open task and any previous directory's uninstall log.

The **Explorer context menu** checkboxes control the explicit commands. Turning on **Open in
VHD Studio** no longer changes the double-click action. The selected default command is checked
and cannot be unchecked until another default is selected, so Explorer never points at a removed
command. **Open in VHD Studio** always opens the main window when invoked, even if double-click
is set to attach or open Maintenance. Maintenance has its own checkbox.

Explorer defaults, menu commands and file type registration affect all users. Changing them
requires administrator approval. The service checks the caller's elevated token before writing
the machine's `Windows.VhdFile` or `Windows.IsoFile` registration. Opening Options or editing
only the auto-mount list keeps the caller's existing permissions.

If you edit Explorer and auto-mount settings together, Options validates the changes
before saving. If a later step fails, check the reported result before retrying. Closing
Options does not undo changes already saved.

### If double-click opens the main window

1. Open **Options**, check the selected action and save any changes.
2. Open **Options → Explorer diagnostics…** to compare the saved action, resolved action,
   status and full Windows command for `.vhd`, `.vhdx` and `.iso` under your account.
   A VHD and a VHDX can use different handlers despite sharing one saved preference.
   **Refresh** rereads these settings without applying edits, opening files or mounting a disk.
3. If a VHD Studio command is missing or points to an old installation, select **Repair
   Explorer integration** in Options and approve the administrator prompt. This refreshes
   VHD Studio's commands for the saved settings. Check the result in diagnostics.
4. If Windows still uses another command or cannot confirm the selection, check the listed
   extensions in **Windows Settings → Apps → Default apps**. VHD Studio preserves your
   per-user choices.

Setup registers VHD Studio's **Open with** handler using `/explorer`. When you choose VHD Studio
as the default app, this handler follows the configured VHD Studio action for that file type.
To use **Windows default** again, also check that your account uses the Windows handler.
The explicit **Open in VHD Studio** command and `VhdStudio.exe "disk.vhdx"` still open the
main window. VSUX has separate password-gated attachment commands.

On Windows 11 the registered commands appear under **Show more options**. Changing the default
does not add a modern Windows 11 context-menu extension. Saving Options notifies Explorer of
the changed registrations. No disk is attached or modified by saving these settings.

### Verification

Regression tests use disposable registry keys outside the real file associations. They cover
switching defaults while preserving explicit Open, missing-command refusal, restoring Mount,
preserving another application's default, and invalid or writable ISO defaults. Diagnostics
tests simulate stale paths, unexpected commands and failed queries without launching a handler.
Installer checks on a disposable runner cover retaining and refreshing read-only and
Maintenance defaults across upgrades, keeping Windows' Mount default and preserving explicit
Open. The checks include an upgrade into a different directory and an uninstall from there.
Uninstall must remove VHD Studio's default values and commands while preserving Windows'
Mount commands. Test cases cover long installation paths, legacy migration and preservation
of third-party file handlers throughout installation, upgrade and uninstall.
