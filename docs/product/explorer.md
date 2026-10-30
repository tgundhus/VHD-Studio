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
The initial installer default remains **Open in VHD Studio**. Existing defaults are read from
Explorer's registration and retained when upgrading.
This includes upgrades into a different install directory: setup verifies the previous service's
exact path against the prior installation's recorded location before stopping it. Uninstall checks
and removes VHD Studio-owned default verbs for VHD/VHDX and ISO independently of the initial
Open task and any previous directory's uninstall log.

The **Explorer context menu** checkboxes control the explicit commands. Turning on **Open in
VHD Studio** no longer changes the double-click action. The selected default command is checked
and cannot be unchecked until another default is selected, so Explorer never points at a removed
command. **Open in VHD Studio** always opens the main window when invoked, even if double-click
is set to attach or open Maintenance. Maintenance has its own checkbox.

These settings are applied by the service to the machine's built-in `Windows.VhdFile` and
`Windows.IsoFile` registrations. They do not replace an explicit per-user default application
chosen in Windows Settings. If a different application handles these files, select the desired
handler in Windows' default-app settings first. VSUX keeps its existing password-gated actions.

On Windows 11 the registered commands appear under **Show more options**. Changing the default
does not add a modern Windows 11 context-menu extension. Saving Options notifies Explorer of
the changed registrations. No disk is attached or modified by saving these settings.

Regression tests use disposable registry keys outside the real file associations. They cover
switching defaults while preserving explicit Open, missing-command refusal, restoring Mount,
preserving another application's default, and invalid or writable ISO defaults.
The disposable-runner installer checks also cover retaining and refreshing read-only and
Maintenance defaults across upgrades, keeping Windows' Mount default, and preserving explicit Open.
They then upgrade into a different directory, verify both defaults and their refreshed commands,
and uninstall from that directory. The checks require VHD Studio's default values and commands
to be removed while Windows' Mount commands remain registered.
