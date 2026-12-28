using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using VhdAttachCommon;
using VhdStudio.Vsux;
using VirtualHardDiskImage;

namespace VhdAttach {
    // A polling result owns no handles. The UI renders the details and the menus from
    // the same inspection, including the letters observed during volume enumeration.
    internal sealed class ImageInspection(string path) {
        internal string FileName { get; } = path;
        internal bool IsVsux => VsuxOperations.IsVsuxPath(FileName);
        internal bool IsIso;
        internal bool PendingLog;
        internal Exception Error;
        internal string PlainFileProblem;
        internal string Device;
        internal (Volume Volume, string Letter)[] Volumes = [];
        internal bool VolumesUnavailable;
        internal FileWithOptions Startup;
        internal string StartupProblem;
        internal VsuxInfo Vsux;
        internal bool Companion;
        internal long? FileSize;
        private DateTime LastWrite;
        internal long? AvailableSpace;
        internal VirtualDiskDetails Details;
        internal int? DeviceId;
        internal Guid Vendor;
        internal int? Subtype;
        internal HardDiskFooter Footer;
        internal DynamicDiskHeader Header;

        internal static ImageInspection Read(string path, ImageInspection previous) {
            var result = new ImageInspection(path);
            try {
                if (result.IsVsux) {
                    result.Companion = File.Exists(path + ".json");
                    result.Vsux = LogRecoveryPrompt.InspectVsux(path);
                    result.Device = result.Vsux.AttachedPath;
                } else {
                    result.ReadOrdinary(previous);
                }
                if (result.Device != null) {
                    try {
                        result.Volumes = Volume.GetVolumesOnPhysicalDrive(result.Device)
                            .Select(v => (v, v.DriveLetter3)).ToArray();
                    } catch (Exception) { result.VolumesUnavailable = true; }
                }
            } catch (PendingVhdxLogException) {
                result.PendingLog = true;
            } catch (Exception error) {
                result.Error = error;
            }
            return result;
        }

        internal bool SameDisplay(ImageInspection old) =>
            old != null && FileName == old.FileName && Error?.Message == old.Error?.Message &&
            PendingLog == old.PendingLog && Device == old.Device && Vsux == old.Vsux && Companion == old.Companion &&
            FileSize == old.FileSize && Details == old.Details && VolumesUnavailable == old.VolumesUnavailable &&
            Volumes.Length == old.Volumes.Length && Volumes.Zip(old.Volumes).All(p =>
                p.First.Volume.VolumeName == p.Second.Volume.VolumeName && p.First.Letter == p.Second.Letter);

        private void ReadOrdinary(ImageInspection previous) {
            var file = new FileInfo(FileName);
            FileSize = file.Length;
            LastWrite = file.LastWriteTimeUtc;
            var settings = ServiceSettings.ReadAutoAttachSettings();
            StartupProblem = settings.Error;
            if (StartupProblem == null) {
                try { Startup = FileWithOptionsCollection.FindEntry(settings.Entries, FileName); }
                catch (Exception error) when (FileWithOptionsCollection.IsImageError(error)) {
                    StartupProblem = "Could not check auto-mount. " + error.Message;
                }
            }
            // Never ask the Windows provider to open a pending log just to show its status.
            PendingLog = VhdxHeader.NeedsLogReplay(FileName);
            if (PendingLog) { return; }

            using var document = new Medo.IO.VirtualDisk(FileName);
            try { document.Open(Medo.IO.VirtualDiskAccessMask.GetInfo | Medo.IO.VirtualDiskAccessMask.Detach); }
            catch {
                if (previous == null && !StrictSafety.Enabled) {
                    try { PlainFileProblem = PlainFile.GetProblem(FileName); } catch (Exception) { }
                }
                throw;
            }
            Device = ReadDevice(document.GetAttachedPath);
            IsIso = document.DiskType == Medo.IO.VirtualDiskType.Iso;
            if (Startup != null && !Startup.IsNetworkPath) {
                try {
                    if (Startup.NeedsIdentityConfirmation) {
                        StartupProblem = "Confirm this image before auto-mounting it.";
                    } else if (FileWithOptions.AutoAttachToken(PathGuard.GetIdentity(FileName),
                            FileWithOptions.ReadAutoAttachDiskId(document)) != Startup.AutoAttachIdentity) {
                        StartupProblem = "The image at this path has changed.";
                    }
                } catch (Exception error) when (FileWithOptionsCollection.IsImageError(error)) {
                    StartupProblem = "Could not verify this image. " + error.Message;
                }
            }

            // Reuse optional metadata between polls. F5 and each explicit selection
            // always request a complete inspection.
            if (previous != null && previous.Error == null && !previous.PendingLog && previous.FileName == FileName
                && previous.Device == Device && previous.FileSize == FileSize && previous.IsIso == IsIso && previous.LastWrite == LastWrite) {
                Details = previous.Details;
                AvailableSpace = previous.AvailableSpace;
                DeviceId = previous.DeviceId;
                Vendor = previous.Vendor;
                Subtype = previous.Subtype;
                Footer = previous.Footer;
                Header = previous.Header;
                return;
            }

            try { AvailableSpace = new DriveInfo(file.Directory.Root.FullName).AvailableFreeSpace; } catch (Exception) { }
            try {
                document.GetVirtualStorageType(out var id, out Vendor);
                DeviceId = id;
            } catch (Exception) { }
            try { Subtype = document.GetProviderSubtype(); } catch (Exception) { }
            try { Details = VirtualDiskImage.GetDetails(FileName); } catch (Exception) { }
            if (Details != null && (Details.Attached == null ||
                !string.Equals(Device, Details.AttachedPath, StringComparison.OrdinalIgnoreCase))) {
                throw new IOException("Windows returned inconsistent attachment information.");
            }
            if (document.DiskType == Medo.IO.VirtualDiskType.Vhd) {
                try {
                    using var stream = new FileStream(FileName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                    var data = new byte[512];
                    stream.Position = stream.Length - data.Length;
                    stream.ReadExactly(data);
                    Footer = new HardDiskFooter(data);
                    if (Footer.DiskType is VhdDiskType.DynamicHardDisk or VhdDiskType.DifferencingHardDisk) {
                        stream.Position = 512;
                        var header = new byte[1024];
                        stream.ReadExactly(header);
                        Header = new DynamicDiskHeader(header);
                    }
                } catch (Exception) { }
            }
        }

        internal static string ReadDevice(Func<string> query) {
            string device;
            try { device = query(); }
            catch (IOException) { return null; } // Medo.GetAttachedPath maps only ERROR_DEV_NOT_EXIST to IOException.
            if (string.IsNullOrWhiteSpace(device)) { throw new InvalidDataException("Windows returned an empty device path."); }
            return device;
        }
    }
}
