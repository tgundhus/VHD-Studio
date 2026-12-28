using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace VhdAttachCommon {
    internal class FileWithOptions {

        public FileWithOptions(string fileNameWithOptions) {
            if (fileNameWithOptions.StartsWith("/")) {
                /*
                 * Each file can have additional settings area that starts with / and ends with next /.
                 * E.g. "/readonly,nodriveletter/D:\Test.vhd" or "/mount=C%3A%5CMounts%5CData/D:\Test.vhdx"
                 */
                var iEndPipe = fileNameWithOptions.IndexOf("/", 1);
                if (iEndPipe < 0) { throw new ArgumentException("Missing the closing slash after the auto-mount options."); }
                var additionalSettings = fileNameWithOptions.Substring(1, iEndPipe - 1);
                this.FileName = fileNameWithOptions.Substring(iEndPipe + 1);
                foreach (var setting in additionalSettings.Split(new char[] { ',' }, StringSplitOptions.RemoveEmptyEntries)) {
                    var iEquals = setting.IndexOf('=');
                    var key = (iEquals < 0) ? setting : setting.Substring(0, iEquals);
                    var value = (iEquals < 0) ? null : Uri.UnescapeDataString(setting.Substring(iEquals + 1));
                    switch (key.Trim().ToUpperInvariant()) {
                        case "READONLY": this.ReadOnly = true; break;
                        case "NODRIVELETTER": this.NoDriveLetter = true; break;
                        case "MOUNT": this.MountFolder = string.IsNullOrEmpty(value) ? null : value; break;
                        case "RETRY":
                            if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds)) {
                                throw new ArgumentException("Invalid auto-mount retry delay.");
                            }
                            this.RetryDelaySeconds = seconds;
                            break;
                        case "IDENTITY": this.AutoAttachIdentity = value; break;
                        case "CONFIRM": this.ConfirmIdentity = true; break;
                    }
                }
            } else {
                this.FileName = fileNameWithOptions;
            }
        }

        public string FileName { get; private set; }
        public bool ReadOnly { get; set; }
        public bool NoDriveLetter { get; set; }

        /// <summary>
        /// Gets/sets empty folder to which the first volume is mounted after attach (null if not used).
        /// </summary>
        public string MountFolder { get; set; }

        // Zero keeps the original increasing retry interval and the old on-disk spelling.
        internal const int MaxRetryDelaySeconds = 300;
        internal int RetryDelaySeconds {
            get;
            set => field = value is >= 0 and <= MaxRetryDelaySeconds ? value
                : throw new ArgumentOutOfRangeException(nameof(RetryDelaySeconds), $"Use 0 to {MaxRetryDelaySeconds} seconds.");
        }

        // Local startup entries bind the volume and file ID, plus the stable virtual disk ID
        // when applicable. ConfirmIdentity is a one-time request, never an authority to attach.
        internal string AutoAttachIdentity { get; set; }
        internal bool ConfirmIdentity { get; set; }
        internal bool IsNetworkPath => FileName.StartsWith(@"\\", StringComparison.Ordinal)
            && !FileName.StartsWith(@"\\.\", StringComparison.Ordinal)
            && (!FileName.StartsWith(@"\\?\", StringComparison.Ordinal) || FileName.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase));
        internal bool NeedsIdentityConfirmation => !IsNetworkPath && string.IsNullOrEmpty(AutoAttachIdentity);

        internal bool MatchesAutoAttachFile(PathGuard.FileIdentity id) =>
            FileName.EndsWith(".iso", StringComparison.OrdinalIgnoreCase)
                ? AutoAttachIdentity == id.Token
                : AutoAttachIdentity?.StartsWith(id.Token + ":", StringComparison.Ordinal) == true;

        internal string ReadAutoAttachIdentity() {
            if (FileName.EndsWith(".vsux", StringComparison.OrdinalIgnoreCase)) {
                throw new InvalidOperationException("VSUX requires an interactive password and cannot be auto-mounted.");
            }
            if (IsNetworkPath) { return null; }
            using var guard = PathGuard.Open(FileName, directory: false, rejectHardLinks: true);
            var path = guard.FinalPath;
            var file = PathGuard.GetIdentity(path);
            if (VhdxHeader.NeedsLogReplay(path)) {
                throw new InvalidOperationException("The VHDX has a pending log. Use Maintenance → Repair → Replay log before confirming auto-mount.");
            }
            var diskId = ReadAutoAttachDiskId(path);
            if (PathGuard.GetIdentity(path) != file) { throw new IOException("The image changed while checking auto-mount. Check it again."); }
            return AutoAttachToken(file, diskId);
        }

        internal static string AutoAttachToken(PathGuard.FileIdentity file, Guid? diskId) =>
            diskId.HasValue ? $"{file.Token}:{diskId.Value:N}" : file.Token;

        internal static Guid? ReadAutoAttachDiskId(string path) {
            if (path.EndsWith(".iso", StringComparison.OrdinalIgnoreCase)) { return null; }
            using var disk = new Medo.IO.VirtualDisk(path);
            disk.Open(Medo.IO.VirtualDiskAccessMask.GetInfo);
            return ReadAutoAttachDiskId(disk);
        }

        internal static Guid? ReadAutoAttachDiskId(Medo.IO.VirtualDisk disk) {
            if (disk.DiskType == Medo.IO.VirtualDiskType.Iso) { return null; }
            // The VHDX linkage ID changes with normal payload writes. Use its persistent disk ID.
            var id = disk.DiskType switch {
                Medo.IO.VirtualDiskType.Vhdx => disk.GetVirtualDiskId(),
                Medo.IO.VirtualDiskType.Vhd => disk.GetIdentifier(),
                _ => Guid.Empty,
            };
            if (id == Guid.Empty) { throw new IOException("The virtual disk ID could not be verified for auto-mount."); }
            return id;
        }

        public override string ToString() {
            var options = new List<string>();
            if (this.ReadOnly) { options.Add("readonly"); }
            if (this.NoDriveLetter) { options.Add("nodriveletter"); }
            if (!string.IsNullOrEmpty(this.MountFolder)) { options.Add("mount=" + Uri.EscapeDataString(this.MountFolder)); }
            if (this.RetryDelaySeconds != 0) { options.Add("retry=" + this.RetryDelaySeconds.ToString(CultureInfo.InvariantCulture)); }
            if (!string.IsNullOrEmpty(this.AutoAttachIdentity)) { options.Add("identity=" + Uri.EscapeDataString(this.AutoAttachIdentity)); }
            if (this.ConfirmIdentity) { options.Add("confirm"); }

            var sb = new StringBuilder();
            if (options.Count >= 1) {
                sb.Append("/");
                sb.Append(string.Join(",", options));
                sb.Append("/");
            }
            sb.Append(this.FileName);
            return sb.ToString();
        }

    }
}
