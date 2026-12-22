using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;

namespace DeskOrganizer
{
    public sealed class ArchiveRule
    {
        public bool Enabled { get; set; }
        public string Pattern { get; set; }
        public string Contains { get; set; }
        public int MinimumAge { get; set; }
        public string Folder { get; set; }
    }

    public sealed class ArchiveSettings
    {
        public string Source { get; set; }
        public string Destination { get; set; }
        public List<ArchiveRule> Rules { get; set; }

        public static ArchiveSettings Defaults()
        {
            return new ArchiveSettings
            {
                Source = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                Destination = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "桌面归档"),
                Rules = new List<ArchiveRule>
                {
                    new ArchiveRule { Enabled = true, Pattern = "*.jpg;*.jpeg;*.png;*.webp;*.gif;*.heic;*.bmp;*.psd", Folder = "图片" },
                    new ArchiveRule { Enabled = true, Pattern = "*.pdf;*.doc;*.docx;*.txt;*.ppt;*.pptx", Folder = "文档" },
                    new ArchiveRule { Enabled = true, Pattern = "*.xls;*.xlsx;*.csv;*.xlsm", Folder = "表格" },
                    new ArchiveRule { Enabled = true, Pattern = "*.zip;*.7z;*.rar", Folder = "压缩包" }
                }
            };
        }
    }

    public sealed class FileIdentity
    {
        public uint Volume { get; set; }
        public ulong Index { get; set; }
        public ulong Length { get; set; }
        public long Created { get; set; }
        public long Modified { get; set; }

        public bool Matches(FileIdentity other)
        {
            return other != null && Volume == other.Volume && Index == other.Index &&
                Length == other.Length && Created == other.Created && Modified == other.Modified;
        }
    }

    public sealed class ArchiveEntry
    {
        public string Source { get; set; }
        public string Target { get; set; }
        public FileIdentity Identity { get; set; }
        public string State { get; set; }
        public string Detail { get; set; }
    }

    public sealed class ArchiveBatch
    {
        public string Id { get; set; }
        public DateTime Timestamp { get; set; }
        public List<ArchiveEntry> Entries { get; set; }
    }

    internal sealed class ArchivePlan
    {
        public readonly List<ArchiveEntry> Entries = new List<ArchiveEntry>();
        public int Ignored;
    }

    internal sealed class ArchiveEngine
    {
        private readonly string data;

        public ArchiveEngine(string dataFolder)
        {
            data = dataFolder;
        }

        private string SettingsPath { get { return Path.Combine(data, "settings.json"); } }
        private string Journal { get { return Path.Combine(data, "history"); } }

        public ArchiveSettings LoadSettings()
        {
            return File.Exists(SettingsPath) ? Read<ArchiveSettings>(SettingsPath) : ArchiveSettings.Defaults();
        }

        public void SaveSettings(ArchiveSettings settings)
        {
            CompileRules(settings.Rules);
            Write(SettingsPath, settings);
        }

        public ArchivePlan Preview(ArchiveSettings settings, string[] selection)
        {
            string destination = FullPath(settings.Destination);
            var rules = CompileRules(settings.Rules).Where(rule => rule.Rule.Enabled).ToArray();
            if (rules.Length == 0)
                throw new ArgumentException("请至少启用一条归档规则。");

            IEnumerable<string> files = selection ?? Directory.EnumerateFiles(FullPath(settings.Source));
            var plan = new ArchivePlan();
            var reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            DateTime now = DateTime.UtcNow;
            foreach (var source in files.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                string name = Path.GetFileName(source);
                var rule = rules.FirstOrDefault(candidate => candidate.Accepts(name));
                if (rule == null)
                {
                    plan.Ignored++;
                    continue;
                }

                var row = new ArchiveEntry { Source = source, State = "ready" };
                try
                {
                    row.Identity = NativeFiles.Identify(source);
                    double age = (now - DateTime.FromFileTimeUtc(row.Identity.Modified)).TotalDays;
                    rule = rules.FirstOrDefault(candidate => age >= candidate.Rule.MinimumAge && candidate.Accepts(name));
                    if (rule == null)
                    {
                        plan.Ignored++;
                        continue;
                    }
                    row.Target = Path.Combine(destination, rule.Rule.Folder.Trim(), name);
                    if (StringComparer.OrdinalIgnoreCase.Equals(row.Source, row.Target))
                        Reject(row, "已在目标位置");
                    else if (Exists(row.Target) || !reserved.Add(row.Target))
                        Reject(row, "目标已有同名项目");
                    else if (!StringComparer.OrdinalIgnoreCase.Equals(NativeFiles.VolumeRoot(row.Source),
                        NativeFiles.VolumeRoot(ExistingAncestor(Path.GetDirectoryName(row.Target)))))
                        Reject(row, "跨盘移动，请选择同一卷上的目标文件夹");
                }
                catch (Exception error)
                {
                    if (!IsFileError(error)) throw;
                    Reject(row, error.Message);
                }
                plan.Entries.Add(row);
            }
            plan.Entries.Sort((left, right) => StringComparer.CurrentCultureIgnoreCase.Compare(left.Source, right.Source));
            return plan;
        }

        public ArchiveBatch Execute(List<ArchiveEntry> entries)
        {
            if (entries.Count == 0 || entries.Any(entry => entry.State != "ready"))
                throw new InvalidOperationException("请先预览并勾选可移动的文件。");

            var batch = new ArchiveBatch
            {
                Id = DateTime.UtcNow.ToString("yyyyMMddHHmmssfff", CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N"),
                Timestamp = DateTime.Now,
                Entries = entries
            };
            foreach (var entry in entries)
                entry.State = "pending";
            Save(batch);

            try
            {
                foreach (var entry in entries)
                {
                    try
                    {
                        string folder = Path.GetDirectoryName(entry.Target);
                        Directory.CreateDirectory(folder);
                        CheckPlainFolder(folder);
                        NativeFiles.Rename(entry.Source, entry.Target, entry.Identity);
                        entry.State = "moved";
                    }
                    catch (Exception error)
                    {
                        if (!IsFileError(error)) throw;
                        entry.State = "failed";
                        entry.Detail = error.Message;
                    }
                }
            }
            finally { Save(batch); }
            return batch;
        }

        public List<ArchiveBatch> History()
        {
            if (!Directory.Exists(Journal))
                return new List<ArchiveBatch>();
            return Directory.EnumerateFiles(Journal, "*.json")
                .OrderByDescending(path => path, StringComparer.Ordinal).Select(Read<ArchiveBatch>).ToList();
        }

        public ArchiveBatch Undo(ArchiveBatch batch)
        {
            try
            {
                foreach (var entry in Enumerable.Reverse(batch.Entries))
                {
                    if (entry.State == "undone" || entry.State == "failed")
                        continue;
                    try
                    {
                        if (Exists(entry.Source) && !Exists(entry.Target) && entry.Identity.Matches(NativeFiles.Identify(entry.Source)))
                        {
                            entry.State = entry.State == "pending" ? "failed" : "undone";
                            entry.Detail = entry.State == "failed" ? "文件仍在原路径" : null;
                        }
                        else
                        {
                            CheckPlainFolder(Path.GetDirectoryName(entry.Source));
                            NativeFiles.Rename(entry.Target, entry.Source, entry.Identity);
                            entry.State = "undone";
                            entry.Detail = null;
                        }
                    }
                    catch (Exception error)
                    {
                        if (!IsFileError(error)) throw;
                        entry.Detail = error.Message;
                    }
                }
            }
            finally { Save(batch); }
            return batch;
        }

        private static void Reject(ArchiveEntry row, string detail)
        {
            row.State = "blocked";
            row.Detail = detail;
        }

        private static string FullPath(string input)
        {
            if (String.IsNullOrWhiteSpace(input) || !Path.IsPathRooted(input) ||
                Path.GetPathRoot(input).Length < 3)
                throw new ArgumentException("请选择一个完整的文件夹路径。");
            return Path.GetFullPath(input);
        }

        private static bool Exists(string path)
        {
            try { File.GetAttributes(path); return true; }
            catch (FileNotFoundException) { return false; }
            catch (DirectoryNotFoundException) { return false; }
        }

        private static string ExistingAncestor(string path)
        {
            while (!Exists(path))
            {
                path = Path.GetDirectoryName(path);
                if (path == null)
                    throw new IOException("找不到目标卷。");
            }
            return path;
        }

        private static void CheckPlainFolder(string path)
        {
            FileAttributes attributes = File.GetAttributes(path);
            if ((attributes & FileAttributes.Directory) == 0 || (attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException("此文件夹是重定向链接或无法用于移动。");
        }

        private static bool IsFileError(Exception error)
        {
            return error is IOException || error is UnauthorizedAccessException || error is Win32Exception;
        }

        private void Save(ArchiveBatch batch)
        {
            Write(Path.Combine(Journal, batch.Id + ".json"), batch);
        }

        private static T Read<T>(string path)
        {
            using (var stream = File.OpenRead(path))
                return (T)new DataContractJsonSerializer(typeof(T)).ReadObject(stream);
        }

        private static void Write<T>(string path, T value)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    new DataContractJsonSerializer(typeof(T)).WriteObject(stream, value);
                    stream.Flush(true);
                }
                if (File.Exists(path))
                    File.Replace(temp, path, null);
                else
                    File.Move(temp, path);
            }
            finally
            {
                File.Delete(temp);
            }
        }

        private sealed class CompiledRule
        {
            public ArchiveRule Rule;
            public Regex Pattern;

            public bool Accepts(string name)
            {
                return Pattern.IsMatch(name) && (String.IsNullOrEmpty(Rule.Contains) ||
                    name.IndexOf(Rule.Contains.Trim(), StringComparison.OrdinalIgnoreCase) >= 0);
            }
        }

        private static CompiledRule[] CompileRules(IEnumerable<ArchiveRule> rules)
        {
            return rules.Select((rule, index) =>
            {
                string folder = (rule.Folder ?? "").Trim();
                string[] patterns = (rule.Pattern ?? "").Split(new[] { ';', '；', ',' }, StringSplitOptions.RemoveEmptyEntries)
                    .Select(item => item.Trim()).Where(item => item.Length > 0).ToArray();
                if (patterns.Length == 0 || folder.Length == 0 || folder == "." || folder == ".." ||
                    folder.EndsWith(".", StringComparison.Ordinal) || folder.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                    Regex.IsMatch(folder, @"^(CON|PRN|AUX|NUL|COM[1-9¹²³]|LPT[1-9¹²³])(?:\.|$)", RegexOptions.IgnoreCase) || rule.MinimumAge < 0)
                    throw new ArgumentException("规则 " + (index + 1) + " 需要有效的文件匹配、子文件夹名和天数。");
                string expression = String.Join("|", patterns.Select(pattern => Regex.Escape(pattern).Replace(@"\*", ".*").Replace(@"\?", ".")));
                return new CompiledRule
                {
                    Rule = rule,
                    Pattern = new Regex(@"\A(?:" + expression + @")\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
                        TimeSpan.FromMilliseconds(80))
                };
            }).ToArray();
        }
    }

    internal static class NativeFiles
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct Info
        {
            public FileAttributes Attributes;
            public uint CreatedLow, CreatedHigh, AccessLow, AccessHigh, ModifiedLow, ModifiedHigh;
            public uint Volume, LengthHigh, LengthLow, Links, IndexHigh, IndexLow;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern SafeFileHandle CreateFile(string path, uint access, FileShare share,
            IntPtr security, FileMode disposition, uint flags, IntPtr template);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetFileInformationByHandle(SafeFileHandle handle, out Info info);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetFileInformationByHandle(SafeFileHandle handle, int infoClass, IntPtr info, uint size);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool GetVolumePathName(string path, StringBuilder volume, uint capacity);

        public static string VolumeRoot(string path)
        {
            var buffer = new StringBuilder(1024);
            if (!GetVolumePathName(path, buffer, (uint)buffer.Capacity))
                throw new Win32Exception();
            return buffer.ToString();
        }

        public static FileIdentity Identify(string path)
        {
            using (var handle = Open(path, false))
                return Identify(handle);
        }

        public static void Rename(string source, string target, FileIdentity expected)
        {
            using (var handle = Open(source, true))
            {
                if (!expected.Matches(Identify(handle)))
                    throw new IOException("文件自预览或归档后已变化，请检查当前位置。");

                byte[] name = Encoding.Unicode.GetBytes(target);
                int lengthOffset = IntPtr.Size * 2;
                int nameOffset = lengthOffset + sizeof(uint);
                int size = nameOffset + name.Length + sizeof(char);
                IntPtr info = Marshal.AllocHGlobal(size);
                try
                {
                    Marshal.WriteIntPtr(info, 0, IntPtr.Zero); // Never replace a destination.
                    Marshal.WriteIntPtr(info, IntPtr.Size, IntPtr.Zero); // Absolute target path.
                    Marshal.WriteInt32(info, lengthOffset, name.Length);
                    Marshal.Copy(name, 0, IntPtr.Add(info, nameOffset), name.Length);
                    Marshal.WriteInt16(info, nameOffset + name.Length, 0);
                    if (!SetFileInformationByHandle(handle, 3, info, (uint)size))
                        throw new Win32Exception();
                }
                finally
                {
                    Marshal.FreeHGlobal(info);
                }
            }
        }

        private static SafeFileHandle Open(string path, bool rename)
        {
            const uint fileReadAttributes = 0x80;
            const uint delete = 0x10000;
            const uint openReparsePoint = 0x00200000;
            const uint backupSemantics = 0x02000000;
            var handle = CreateFile(path, fileReadAttributes | (rename ? delete : 0),
                rename ? FileShare.Read : FileShare.ReadWrite | FileShare.Delete,
                IntPtr.Zero, FileMode.Open, openReparsePoint | backupSemantics, IntPtr.Zero);
            if (!handle.IsInvalid)
                return handle;
            var error = new Win32Exception();
            handle.Dispose();
            throw error;
        }

        private static FileIdentity Identify(SafeFileHandle handle)
        {
            Info info;
            if (!GetFileInformationByHandle(handle, out info))
                throw new Win32Exception();
            if ((info.Attributes & (FileAttributes.ReparsePoint | FileAttributes.Directory | FileAttributes.System)) != 0 || info.Links > 1)
                throw new IOException("已跳过文件夹、系统文件、占位文件或链接。");
            return new FileIdentity
            {
                Volume = info.Volume,
                Index = Number(info.IndexHigh, info.IndexLow),
                Length = Number(info.LengthHigh, info.LengthLow),
                Created = (long)Number(info.CreatedHigh, info.CreatedLow),
                Modified = (long)Number(info.ModifiedHigh, info.ModifiedLow)
            };
        }

        private static ulong Number(uint high, uint low) { return ((ulong)high << 32) | low; }
    }
}
