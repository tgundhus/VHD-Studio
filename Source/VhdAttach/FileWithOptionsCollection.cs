using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using VhdAttachCommon;

namespace VhdAttach {
    internal class FileWithOptionsCollection : List<FileWithOptions> {

        public FileWithOptionsCollection(IEnumerable<FileWithOptions> collection) : base(collection) { }

        internal static FileWithOptions FindEntry(IEnumerable<FileWithOptions> entries, string fileName) {
            if (string.IsNullOrEmpty(fileName)) { return null; }
            string servicePath = null;
            foreach (var item in entries) {
                if (string.Equals(item.FileName, fileName, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(item.FileName, servicePath ??= PathHelper.ToServicePath(fileName), StringComparison.OrdinalIgnoreCase)) {
                    return item;
                }
            }
            return null;
        }

        internal static FileWithOptions NewEntry(string fileName) {
            var entry = new FileWithOptions(PathHelper.ToServicePath(fileName)) {
                ReadOnly = fileName.EndsWith(".iso", StringComparison.OrdinalIgnoreCase),
            };
            entry.AutoAttachIdentity = entry.ReadAutoAttachIdentity();
            return entry;
        }

        internal static bool IsImageError(Exception ex) =>
            ex is IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException
                or ArgumentException or NotSupportedException or Win32Exception;

        internal void SetReadOnly(string fileName, bool readOnly) {
            var entry = FindEntry(this, fileName);
            if (entry == null) {
                entry = NewEntry(fileName);
                Add(entry);
            }
            // Editing a mode must never rebind an existing path or change its boot order.
            entry.ReadOnly = readOnly || entry.FileName.EndsWith(".iso", StringComparison.OrdinalIgnoreCase);
        }

        public bool Remove(string fileName) {
            return Remove(FindEntry(this, fileName));
        }

    }
}
