// Kinds of archive the bundled 7-Zip reads but the SevenZipSharp library doesn't know by name: Zstandard (.zst,
// .tar.zst), Hyper-V and VMware disks (.vhdx, .vmdk), QEMU disks (.qcow2) and Linux disk images (ext2/3/4). Each is told
// to the library by 7-Zip's own number for it, and recognised here by the first bytes of the file, as the library's own
// check doesn't know them either. Some kinds it does know (SquashFS, NTFS, FAT, disk images with partitions, Windows
// Installer files, and disc images that hold both ISO 9660 and UDF, which its check takes for TAR) are recognised here
// too, as its check misses them.
// lang.py: only Lang.T texts
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using SevenZip;

namespace Kudupack.Core
{
    public static class MoreFormats
    {
        /// <summary>Zstandard (.zst): one packed file, often a TAR.</summary>
        public const InArchiveFormat Zstd = (InArchiveFormat)1001;
        /// <summary>Hyper-V's virtual disks (.vhdx).</summary>
        public const InArchiveFormat Vhdx = (InArchiveFormat)1002;
        /// <summary>VMware's virtual disks (.vmdk).</summary>
        public const InArchiveFormat Vmdk = (InArchiveFormat)1003;
        /// <summary>QEMU's virtual disks (.qcow, .qcow2).</summary>
        public const InArchiveFormat Qcow = (InArchiveFormat)1004;
        /// <summary>Linux disk images (ext2, ext3, ext4).</summary>
        public const InArchiveFormat Ext = (InArchiveFormat)1005;

        /// <summary>The added kinds: 7-Zip's number for each, and its name in words.</summary>
        private static readonly (InArchiveFormat Format, byte Id, string Label)[] Added =
        {
            (Zstd, 0x0E, "ZST"), (Vhdx, 0xC4, "VHDX"), (Vmdk, 0xC8, "VMDK"), (Qcow, 0xCA, "QCOW"), (Ext, 0xC7, "EXT")
        };

        private static readonly object Gate = new object();
        private static bool _registered;

        /// <summary>
        /// Tells SevenZipSharp which 7-Zip kind each added number stands for (its list of kinds is private, so it's
        /// reached by reflection). Safe to call more than once.
        /// </summary>
        public static void Register()
        {
            lock (Gate)
            {
                if (_registered) return;
                var formats = typeof(SevenZipExtractor).Assembly.GetType("SevenZip.Formats");
                var field = formats?.GetField("InFormatGuids", BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static);
                if (!(field?.GetValue(null) is Dictionary<InArchiveFormat, Guid> guids))
                    throw new InvalidOperationException("This version of SevenZipSharp keeps its kinds of archive differently.");
                foreach (var (format, id, _) in Added)
                    guids[format] = new Guid($"23170f69-40c1-278a-1000-000110{id:X2}0000");
                _registered = true;
            }
        }

        /// <summary>The name in words of an added kind, or null for the library's own.</summary>
        public static string Label(InArchiveFormat f) => Added.Where(a => a.Format == f).Select(a => a.Label).FirstOrDefault();

        /// <summary>
        /// The kind of archive a file is, when it's one the library's own check misses; otherwise null (the library
        /// finds it). Strong marks are trusted anywhere; weak ones (two bytes) only with the file ending that goes with
        /// them.
        /// </summary>
        public static InArchiveFormat? Detect(string path)
        {
            byte[] head;
            long length;
            try
            {
                using (var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    length = f.Length;
                    // Disk and disc images are read further: an ISO's own marks start 32 KB in.
                    head = new byte[(int)Math.Min(length, IsDiskImage(Path.GetExtension(path).ToLowerInvariant()) ? DiscMarksEnd : 4096)];
                    var read = 0;
                    while (read < head.Length)
                    {
                        var n = f.Read(head, read, head.Length - read);
                        if (n <= 0) break;
                        read += n;
                    }
                    if (read < head.Length) Array.Resize(ref head, read);
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                return null; // the library says why it can't be read
            }
            var ext = Path.GetExtension(path).ToLowerInvariant();
            return Detect(head, ext);
        }

        /// <summary>Endings of disk and disc images, whose marks are only trusted with them.</summary>
        private static bool IsDiskImage(string ext) =>
            ext == ".img" || ext == ".ima" || ext == ".ext2" || ext == ".ext3" || ext == ".ext4" || ext == ".iso" || ext == ".udf";

        /// <summary>How far in a disc's marks are looked for: its first 32 sectors of 2 KB.</summary>
        private const int DiscMarksEnd = 32 * 2048;

        /// <summary>The kind from the first bytes (4 KB, 64 KB for disk images) and the file's ending (".img"), or null.</summary>
        public static InArchiveFormat? Detect(byte[] head, string ext)
        {
            bool At(int offset, params byte[] mark) =>
                head.Length >= offset + mark.Length && !mark.Where((b, i) => head[offset + i] != b).Any();
            bool Text(int offset, string mark) => At(offset, mark.Select(c => (byte)c).ToArray());

            // Zstandard: a frame (28 B5 2F FD), or a skippable frame first (5? 2A 4D 18).
            if (At(0, 0x28, 0xB5, 0x2F, 0xFD)) return Zstd;
            if (head.Length >= 4 && (head[0] & 0xF0) == 0x50 && At(1, 0x2A, 0x4D, 0x18)) return Zstd;
            if (Text(0, "vhdxfile")) return Vhdx;
            if (Text(0, "KDMV") || Text(0, "COWD")) return Vmdk;
            if (At(0, (byte)'Q', (byte)'F', (byte)'I', 0xFB)) return Qcow;
            if (Text(0, "hsqs") || Text(0, "sqsh")) return InArchiveFormat.SquashFS;
            // Windows Installer files (.msi, .msp, .msm) are compound files; the library would find a CAB inside instead.
            if (At(0, 0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1) && (ext == ".msi" || ext == ".msp" || ext == ".msm"))
                return InArchiveFormat.Compound;

            // Disk images: only with an ending that says so, as their marks are short.
            if (!IsDiskImage(ext)) return null;
            // A disc image: UDF when it has it (the newer disc format: long names and files of 4 GB or more, as 7-Zip itself
            // prefers), else ISO 9660 (with Joliet's names).
            for (var sector = 16; sector < 32; sector++)
                if (Text(sector * 2048 + 1, "NSR02") || Text(sector * 2048 + 1, "NSR03")) return InArchiveFormat.Udf;
            if (Text(0x8001, "CD001") || Text(0x8801, "CD001") || Text(0x9001, "CD001")) return InArchiveFormat.Iso;
            if (At(1080, 0x53, 0xEF)) return Ext;
            if (Text(3, "NTFS    ")) return InArchiveFormat.Ntfs;
            var bootMark = At(510, 0x55, 0xAA);
            if (bootMark && (Text(54, "FAT") || Text(82, "FAT32"))) return InArchiveFormat.Fat;
            if (bootMark) return InArchiveFormat.Mbr;
            return null;
        }
    }
}
