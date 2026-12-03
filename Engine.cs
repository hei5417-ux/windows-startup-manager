using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Xml;
using Microsoft.Win32;

namespace StartupManager {
    [DataContract]
    public sealed class Slot {
        [DataMember] public string Kind, Path, Name;
        public string Id { get { return Kind + "|" + Path + "|" + Name; } }
    }
    [DataContract]
    public sealed class Change {
        [DataMember] public Slot Slot;
        [DataMember] public string Before, After;
    }
    [DataContract]
    public sealed class Edit {
        [DataMember] public string AppId, Name, Executable, Arguments, WorkingDirectory, Label;
        [DataMember] public List<Change> Changes = new List<Change>();
    }
    [DataContract]
    public sealed class Journal {
        [DataMember] public string Owner;
        [DataMember] public Edit Pending;
        [DataMember] public List<Edit> History = new List<Edit>();
    }
    [DataContract]
    public sealed class Rule {
        [DataMember] public string Executable, Arguments, WorkingDirectory, Mode;
        [DataMember] public int Seconds;
    }
    public sealed class Entry {
        public string Name, Executable, Arguments, WorkingDirectory, Source, Location, Status, LastResult;
        public string IconLocation;
        public bool Enabled, Missing, Writable, Cleanable, Managed, System, Catalog, Uncertain, Technical, PolicyLocked;
        public Slot Slot;
        public string Snapshot;
    }
    public sealed class App {
        public string Id, Name, Executable, Arguments, WorkingDirectory;
        public List<Entry> Entries = new List<Entry>();
        public bool CanRestore, ExecutableAvailable;
        public string LastChange;
        public string IconLocation { get {
            var custom = Entries.Select(x => x.IconLocation).FirstOrDefault(x => !String.IsNullOrEmpty(x));
            return !String.IsNullOrEmpty(Executable) && !Missing ? Executable : custom;
        } }
        public bool HasWindowsStartupSwitch { get { return Entries.Any(x => x.Source == "打包应用启动任务" && !x.PolicyLocked); } }
        public bool RecoveryOnly { get { return CanRestore && OnlyCatalog && !ExecutableAvailable && Entries.Count == 0; } }
        public bool HasUserStartup { get { return Entries.Any(x => !x.Catalog && !x.Technical); } }
        public bool IsTechnical { get { return Entries.Count != 0 && Entries.All(x => x.Technical); } }
        public bool NeedsAttention { get { return HasUserStartup && (Missing || EnabledCount > 1); } }
        public bool CanEdit {
            get {
                return !RecoveryOnly && !IsTechnical && !String.IsNullOrEmpty(Executable) &&
                    Executable.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
                    !Entries.Any(x => x.Enabled && !x.Catalog && !x.Writable);
            }
        }
        public int EnabledCount { get { return Entries.Count(x => x.Enabled && !x.Catalog); } }
        public bool Missing { get { return Entries.Any(x => x.Missing && !x.Catalog); } }
        public bool OnlyCatalog { get { return Entries.All(x => x.Catalog); } }
        public string Status {
            get {
                if (RecoveryOnly) return "已清理";
                if (EnabledCount > 1) return "重复启动";
                if (Missing) return "目标丢失";
                var active = Entries.FirstOrDefault(x => x.Enabled && !x.Catalog);
                if (active != null) return active.Status;
                if (Entries.Any(x => x.Uncertain)) return "需核实";
                return !OnlyCatalog || CanRestore ? "已关闭" : "未设置";
            }
        }
    }
    public sealed class Inventory {
        public List<App> Apps = new List<App>();
        public List<string> Warnings = new List<string>();
        public string LastEdit;
    }

    public sealed class Engine {
        internal const string RunPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        internal const string RunOncePath = @"Software\Microsoft\Windows\CurrentVersion\RunOnce";
        internal const string Approved = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved";
        private const string Marker = "PortableStartupManager:1:";
        private readonly string dataFile;
        private readonly string owner;
        private readonly string sid;
        internal readonly string TaskPrefix;
        private readonly string userStartup;
        private readonly string allStartup;
        private readonly dynamic scheduler;
        private readonly dynamic root;
        private Journal journal;
        private readonly List<string> warnings = new List<string>();

        public Engine(string dataDirectory) {
            using (var identity = WindowsIdentity.GetCurrent()) sid = identity.User.Value;
            owner = Environment.MachineName + "|" + sid;
            TaskPrefix = "PortableStartup-" + Hash(sid).Substring(0, 10) + "-";
            userStartup = Environment.GetFolderPath(Environment.SpecialFolder.Startup);
            allStartup = Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup);
            dataFile = System.IO.Path.Combine(dataDirectory, "startup-" + Hash(owner).Substring(0, 16) + ".json");
            try {
                scheduler = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service", true));
                scheduler.Connect();
                root = scheduler.GetFolder("\\");
            } catch (Exception e) {
                warnings.Add("无法读取计划任务：" + e.Message);
            }
            journal = File.Exists(dataFile) ? FromJson<Journal>(File.ReadAllText(dataFile)) : new Journal { Owner = owner };
            if (journal.Owner != owner || journal.History == null)
                throw new InvalidDataException("恢复记录不属于当前 Windows 用户。");
        }

        internal static string Hash(string input) {
            using (var sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(input))).Replace("-", "").ToLowerInvariant();
        }
        internal static string Json<T>(T value) {
            using (var stream = new MemoryStream()) {
                new DataContractJsonSerializer(typeof(T)).WriteObject(stream, value);
                return Encoding.UTF8.GetString(stream.ToArray());
            }
        }
        internal static T FromJson<T>(string value) {
            using (var stream = new MemoryStream(Encoding.UTF8.GetBytes(value)))
                return (T)new DataContractJsonSerializer(typeof(T)).ReadObject(stream);
        }
        private void Save() {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(dataFile));
            string temp = dataFile + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try {
                byte[] bytes = new UTF8Encoding(false).GetBytes(Json(journal));
                using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None)) {
                    stream.Write(bytes, 0, bytes.Length);
                    stream.Flush(true);
                }
                if (File.Exists(dataFile)) File.Replace(temp, dataFile, null);
                else File.Move(temp, dataFile);
            } finally { if (File.Exists(temp)) File.Delete(temp); }
        }
        private T Locked<T>(Func<T> action) {
            using (var mutex = new Mutex(false, @"Local\PortableStartupManager-" + Hash(owner).Substring(0, 20))) {
                bool locked = false;
                try {
                    try { locked = mutex.WaitOne(3000); } catch (AbandonedMutexException) { locked = true; }
                    if (!locked) throw new InvalidOperationException("另一个窗口正在修改启动设置，请稍后重试。");
                    if (File.Exists(dataFile)) journal = FromJson<Journal>(File.ReadAllText(dataFile));
                    if (journal.Owner != owner || journal.History == null) throw new InvalidDataException("恢复记录不可用。");
                    return action();
                } finally { if (locked) mutex.ReleaseMutex(); }
            }
        }

        internal static string Expand(string path) {
            if (String.IsNullOrWhiteSpace(path)) return "";
            string result = Environment.ExpandEnvironmentVariables(path.Trim().Trim('"'));
            if (result.StartsWith(@"\SystemRoot\", StringComparison.OrdinalIgnoreCase))
                return Environment.GetFolderPath(Environment.SpecialFolder.Windows) + result.Substring(11);
            return result;
        }
        internal static Rule Parse(string command) {
            if (String.IsNullOrWhiteSpace(command)) return new Rule { Executable = "", Arguments = "" };
            var match = Regex.Match(command.Trim(), "^\"([^\"]+)\"\\s*(.*)$");
            if (!match.Success) match = Regex.Match(command.Trim(), @"^(.+?\.(?:exe|com|bat|cmd|dll|vbs|ps1|sys))(?=\s|$)\s*(.*)$", RegexOptions.IgnoreCase);
            if (!match.Success) return new Rule { Executable = "", Arguments = command };
            string executable = Expand(match.Groups[1].Value);
            if (!System.IO.Path.IsPathRooted(executable)) {
                if (executable.IndexOfAny(new[] { '\\', '/' }) >= 0)
                    return new Rule { Executable = "", Arguments = command };
                string candidate = System.IO.Path.Combine(Environment.SystemDirectory, executable);
                executable = File.Exists(candidate) ? candidate : "";
            }
            return new Rule { Executable = executable, Arguments = match.Groups[2].Value };
        }
        internal static string AppId(string exe) {
            return Hash(System.IO.Path.GetFullPath(exe).ToUpperInvariant()).Substring(0, 24);
        }
        private static string NameOf(string path, string fallback) {
            if (String.IsNullOrEmpty(path)) return fallback;
            return System.IO.Path.GetFileNameWithoutExtension(path) ?? fallback;
        }
        private static bool FixedDisk(string path) {
            try { return new DriveInfo(System.IO.Path.GetPathRoot(path)).DriveType == DriveType.Fixed; }
            catch { return false; }
        }
        private static bool SystemPath(string path) {
            if (String.IsNullOrEmpty(path)) return false;
            string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows).TrimEnd('\\') + "\\";
            return path.StartsWith(windows, StringComparison.OrdinalIgnoreCase);
        }
        private static bool IsExe(string path) {
            return !String.IsNullOrEmpty(path) && path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);
        }
        private static bool IsSafeMissing(string path) {
            return IsExe(path) && FixedDisk(path) && !SystemPath(path) && !File.Exists(path);
        }
        private static bool IsMissing(string path) {
            return !String.IsNullOrWhiteSpace(path) && FixedDisk(path) && !File.Exists(path);
        }
        private static object RegValue(RegistryKey key, string name) {
            return key == null ? null : key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        }
        private static bool ApprovedEnabled(RegistryKey hive, string section, string name) {
            using (var key = hive.OpenSubKey(Approved + "\\" + section)) {
                var bytes = RegValue(key, name) as byte[];
                return bytes == null || bytes.Length == 0 || (bytes[0] != 3 && bytes[0] != 7);
            }
        }

        private void RegistryEntries(List<Entry> items, RegistryHive which, RegistryView view, string path, bool writable) {
            using (var hive = RegistryKey.OpenBaseKey(which, view))
            using (var stateHive = RegistryKey.OpenBaseKey(which, RegistryView.Registry64))
            using (var key = hive.OpenSubKey(path)) {
                if (key == null) return;
                bool current = which == RegistryHive.CurrentUser;
                bool once = path.EndsWith("RunOnce", StringComparison.OrdinalIgnoreCase);
                string section = !current && view == RegistryView.Registry32 ? "Run32" : "Run";
                foreach (string name in key.GetValueNames()) {
                    string cmd = RegValue(key, name) as string;
                    if (cmd == null) continue;
                    var rule = Parse(cmd);
                    var entry = new Entry {
                        Name = name, Executable = rule.Executable, Arguments = rule.Arguments,
                        Source = once ? "注册表 · 一次性" : "注册表",
                        Location = key.Name + " [" + name + "]" + (view == RegistryView.Registry32 ? " (32 位)" : ""),
                        Enabled = once || ApprovedEnabled(stateHive, section, name),
                        Missing = IsMissing(rule.Executable), System = !current || SystemPath(rule.Executable),
                        Uncertain = String.IsNullOrEmpty(rule.Executable)
                    };
                    entry.Status = entry.Enabled ? (once ? "登录时运行一次" : "登录时启动") : "已关闭";
                    entry.Writable = writable && !once && !entry.System && IsExe(rule.Executable);
                    entry.Cleanable = entry.Writable && IsSafeMissing(rule.Executable);
                    if (entry.Writable) {
                        entry.Slot = new Slot { Kind = "registry", Path = path, Name = name };
                        entry.Snapshot = KeySnapshot(key, name);
                    }
                    items.Add(entry);
                }
            }
        }

        private void Links(List<Entry> items, string directory, bool startup, bool current, dynamic shell, int depth) {
            if (depth > 8 || !Directory.Exists(directory)) return;
            foreach (var link in Directory.EnumerateFiles(directory, "*.lnk")) {
                try {
                    dynamic shortcut = shell.CreateShortcut(link);
                    string exe = Expand((string)shortcut.TargetPath);
                    string args = (string)shortcut.Arguments ?? "";
                    string work = Expand((string)shortcut.WorkingDirectory);
                    if (!startup && (!IsExe(exe) || !File.Exists(exe) || IgnoreCatalog(exe))) continue;
                    bool enabled = false;
                    if (startup) {
                        using (var hive = RegistryKey.OpenBaseKey(current ? RegistryHive.CurrentUser : RegistryHive.LocalMachine, RegistryView.Registry64))
                            enabled = ApprovedEnabled(hive, "StartupFolder", System.IO.Path.GetFileName(link));
                    }
                    var entry = new Entry {
                        Name = NameOf(link, "快捷方式"), Executable = exe, Arguments = args, WorkingDirectory = work,
                        IconLocation = AppImages.LocalReference((string)shortcut.IconLocation),
                        Source = startup ? "启动文件夹" : "开始菜单", Location = link, Enabled = enabled,
                        Status = enabled ? "登录时启动" : "已关闭", Catalog = !startup,
                        System = startup && (!current || SystemPath(exe)), Missing = startup && IsMissing(exe),
                        Uncertain = startup && String.IsNullOrWhiteSpace(exe)
                    };
                    entry.Writable = startup && current && !entry.System && IsExe(exe) && (File.GetAttributes(link) & FileAttributes.ReparsePoint) == 0;
                    entry.Cleanable = entry.Writable && IsSafeMissing(exe);
                    if (entry.Writable) {
                        entry.Slot = new Slot { Kind = "shortcut", Path = link };
                        entry.Snapshot = Convert.ToBase64String(File.ReadAllBytes(link));
                    }
                    items.Add(entry);
                    Marshal.FinalReleaseComObject(shortcut);
                } catch (Exception e) { if (startup) warnings.Add("无法读取启动快捷方式 " + System.IO.Path.GetFileName(link) + "：" + e.Message); }
            }
            if (!startup) foreach (string child in Directory.EnumerateDirectories(directory)) {
                if ((File.GetAttributes(child) & FileAttributes.ReparsePoint) == 0) Links(items, child, false, current, shell, depth + 1);
            }
        }
        private static bool IgnoreCatalog(string exe) {
            string name = System.IO.Path.GetFileNameWithoutExtension(exe);
            return Regex.IsMatch(name, @"(?i)^(?:unins(?:tall)?|uninstaller|setup|updater)(?:[._-]?\d+)?$");
        }
        private void Catalog(List<Entry> items, RegistryHive which, RegistryView view) {
            using (var hive = RegistryKey.OpenBaseKey(which, view))
            using (var key = hive.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall")) {
                if (key == null) return;
                foreach (string name in key.GetSubKeyNames()) {
                    try {
                        using (var child = key.OpenSubKey(name)) {
                            string label = RegValue(child, "DisplayName") as string;
                            if (String.IsNullOrWhiteSpace(label) || Object.Equals(RegValue(child, "SystemComponent"), 1)) continue;
                            string icon = RegValue(child, "DisplayIcon") as string ?? "";
                            string exe = Expand(Regex.Replace(icon, @",\s*-?\d+\s*$", ""));
                            if (!IsExe(exe) || !File.Exists(exe) || IgnoreCatalog(exe) || SystemPath(exe))
                                exe = "";
                            items.Add(new Entry { Name = label, Executable = exe, Source = "已安装应用",
                                Location = child.Name, Catalog = true, IconLocation = AppImages.LocalReference(icon), System = String.IsNullOrEmpty(exe) });
                        }
                    } catch (Exception) { }
                }
            }
        }
        private void Packaged(List<Entry> items) {
            var shellIcons = AppImages.PackagedIcons();
            const string path = @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\SystemAppData";
            using (var k = Registry.CurrentUser.OpenSubKey(path)) {
                if (k == null) return;
                foreach (string family in k.GetSubKeyNames()) {
                    using (var sub = k.OpenSubKey(family)) {
                        if (sub == null) continue;
                        foreach (string name in sub.GetSubKeyNames().Where(n => !new[] { "Schemas", "HAM", "PSR", "SplashScreen" }.Contains(n))) {
                            using (var record = sub.OpenSubKey(name)) {
                                object state = RegValue(record, "State");
                                if (!(state is int) || (int)state < 0 || (int)state > 4) continue;
                                bool enabled = (int)state == 2 || (int)state == 4;
                                string icon;
                                shellIcons.TryGetValue(family, out icon);
                                items.Add(new Entry { Name = family.Split('_')[0], Source = "打包应用启动任务",
                                    Location = family + " / " + name, Enabled = enabled, System = true,
                                    IconLocation = icon, PolicyLocked = (int)state == 3 || (int)state == 4,
                                    Status = enabled ? "登录时启动" : "已关闭" });
                            }
                        }
                    }
                }
            }
        }
        private void Services(List<Entry> items) {
            using (var root = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services")) {
                if (root == null) return;
                foreach (string name in root.GetSubKeyNames()) {
                    try {
                        using (var service = root.OpenSubKey(name)) {
                            object start = RegValue(service, "Start"), type = RegValue(service, "Type");
                            if (!(start is int) || !(type is int)) continue;
                            bool driver = ((int)type & 0x0b) != 0;
                            bool autostart = driver ? (int)start <= 2 : (int)start == 2 && ((int)type & 0x30) != 0;
                            if (!autostart) continue;
                            string display = RegValue(service, "DisplayName") as string;
                            string image = RegValue(service, "ImagePath") as string;
                            var rule = Parse(image);
                            bool delay = Object.Equals(RegValue(service, "DelayedAutostart"), 1);
                            items.Add(new Entry { Name = String.IsNullOrEmpty(display) || display.StartsWith("@") ? name : display,
                                Executable = rule.Executable, Arguments = rule.Arguments, Source = driver ? "驱动程序" : "自动服务",
                                Location = name, Enabled = true, System = true, Missing = IsMissing(rule.Executable),
                                Status = driver ? "驱动自动加载" : delay ? "服务延迟启动" : "服务自动启动" });
                        }
                    } catch (Exception) { }
                }
            }
        }
        private bool CurrentPrincipal(string account) {
            if (String.IsNullOrEmpty(account)) return false;
            if (String.Equals(account, sid, StringComparison.OrdinalIgnoreCase)) return true;
            try { return new NTAccount(account).Translate(typeof(SecurityIdentifier)).Value == sid; }
            catch (IdentityNotMappedException) { return false; }
        }
        private static bool MissingCom(COMException e) {
            return e.ErrorCode == unchecked((int)0x80070002) || e.ErrorCode == unchecked((int)0x80070003);
        }
        private Rule OwnRule(dynamic task) {
            var xml = new XmlDocument { XmlResolver = null };
            xml.LoadXml((string)task.Xml);
            var ns = new XmlNamespaceManager(xml.NameTable);
            ns.AddNamespace("t", "http://schemas.microsoft.com/windows/2004/02/mit/task");
            Func<string, string> read = path => {
                var node = xml.SelectSingleNode("/t:Task/" + path, ns);
                return node == null ? "" : node.InnerText;
            };
            string description = read("t:RegistrationInfo/t:Description");
            string runLevel = read("t:Principals/t:Principal/t:RunLevel");
            if (!description.StartsWith(Marker, StringComparison.Ordinal) ||
                !CurrentPrincipal(read("t:Principals/t:Principal/t:UserId")) ||
                read("t:Principals/t:Principal/t:LogonType") != "InteractiveToken" ||
                (runLevel != "" && runLevel != "LeastPrivilege") ||
                xml.SelectNodes("/t:Task/t:Actions/*", ns).Count != 1 ||
                xml.SelectNodes("/t:Task/t:Triggers/*", ns).Count != 1 ||
                read("t:Settings/t:Enabled") == "false")
                throw new InvalidOperationException("发现已被其他程序修改的同名任务。");
            var rule = FromJson<Rule>(Encoding.UTF8.GetString(Convert.FromBase64String(description.Substring(Marker.Length))));
            const string exec = "t:Actions/t:Exec/";
            const string trigger = "t:Triggers/t:LogonTrigger/";
            string delay = read(trigger + "t:Delay");
            if (read(exec + "t:Command") != rule.Executable ||
                read(exec + "t:Arguments") != (rule.Arguments ?? "") ||
                read(exec + "t:WorkingDirectory") != (rule.WorkingDirectory ?? "") ||
                read(trigger + "t:Enabled") == "false" ||
                !CurrentPrincipal(read(trigger + "t:UserId")) ||
                XmlConvert.ToTimeSpan(String.IsNullOrEmpty(delay) ? "PT0S" : delay).TotalSeconds != rule.Seconds ||
                (read("t:Settings/t:RunOnlyIfIdle") == "true") != (rule.Mode == "idle"))
                throw new InvalidOperationException("计划任务内容已在外部修改，请检查任务计划程序。");
            return rule;
        }

        private void ReadTasks(dynamic folder, List<Entry> items) {
            try {
                foreach (dynamic task in folder.GetTasks(1)) {
                    try { ReadTask(task, items); }
                    catch (Exception e) { warnings.Add("无法识别任务 " + (string)task.Name + "：" + e.Message); }
                }
                foreach (dynamic child in folder.GetFolders(0)) ReadTasks(child, items);
            } catch (COMException e) { warnings.Add("部分计划任务不可读：" + e.Message); }
        }
        private void ReadTask(dynamic task, List<Entry> items) {
            var def = task.Definition;
            var triggers = def.Triggers;
            bool relevant = false, active = false, logonOnly = (int)triggers.Count == 1, startup = false;
            int seconds = 0;
            bool idle = def.Settings.RunOnlyIfIdle;
            foreach (dynamic trigger in triggers) {
                int type = trigger.Type;
                if (type != 9) logonOnly = false;
                if (type != 8 && type != 9 && type != 6) continue;
                if (type == 9 && !String.IsNullOrEmpty((string)trigger.UserId) && !CurrentPrincipal((string)trigger.UserId)) continue;
                relevant = true;
                active |= (bool)trigger.Enabled;
                if (type == 8) startup = true;
                if (type == 6) idle = true;
                if (type == 9 || type == 8) {
                    string delay = (string)trigger.Delay;
                    if (!String.IsNullOrEmpty(delay)) seconds = Math.Max(seconds, (int)XmlConvert.ToTimeSpan(delay).TotalSeconds);
                }
            }
            if (!relevant) return;
            string name = task.Name, path = task.Path;
            bool enabled = active && (bool)task.Enabled;
            bool managed = path == "\\" + name && name.StartsWith(TaskPrefix, StringComparison.OrdinalIgnoreCase);
            bool builtin = path.StartsWith(@"\Microsoft\", StringComparison.OrdinalIgnoreCase);
            foreach (dynamic action in def.Actions) {
                if ((int)action.Type != 0) {
                    items.Add(new Entry { Name = name, Source = "计划任务", Location = path,
                        Enabled = enabled, System = true, Status = enabled ? "系统任务" : "已关闭", Uncertain = true });
                    continue;
                }
                string exe = Expand((string)action.Path), args = (string)action.Arguments, work = Expand((string)action.WorkingDirectory);
                if (!System.IO.Path.IsPathRooted(exe)) exe = Parse(exe).Executable;
                bool writable = !builtin && !managed && !SystemPath(exe) && IsExe(exe) && logonOnly &&
                    (int)def.Actions.Count == 1 && IsCurrentUserTask(task);
                string display = managed || name.IndexOf(".S-1-", StringComparison.OrdinalIgnoreCase) >= 0 ? NameOf(exe, name) : name;
                var entry = new Entry { Name = display, Executable = exe, Arguments = args,
                    WorkingDirectory = work, Source = managed ? "本工具 · 计划任务" : "计划任务",
                    Location = path, Enabled = enabled, Managed = managed, System = !managed && !writable,
                    Missing = IsMissing(exe), Writable = writable || managed, Uncertain = String.IsNullOrEmpty(exe),
                    LastResult = TaskResult(task),
                    Status = !enabled ? "已关闭" : idle ? "空闲时启动" : seconds > 0 ? "延迟 " + seconds + " 秒" : startup ? "开机时启动" : "登录时启动" };
                if (managed) {
                    try {
                        Rule rule = OwnRule(task);
                        entry.Slot = new Slot { Kind = "managed-task", Path = path, Name = name };
                        entry.Snapshot = Json(rule);
                        entry.Cleanable = IsSafeMissing(exe);
                    } catch (Exception) { entry.Managed = entry.Writable = false; entry.System = true; entry.Uncertain = true; }
                } else if (writable) {
                    entry.Slot = new Slot { Kind = "external-task", Path = path, Name = name };
                    entry.Snapshot = TaskEnabledSnapshot(task);
                    entry.Cleanable = IsSafeMissing(exe) && HasTaskBackup(entry.Snapshot);
                }
                items.Add(entry);
            }
        }
        private bool IsCurrentUserTask(dynamic task) {
            return IsCurrentUserTaskXml((string)task.Xml);
        }
        private bool IsCurrentUserTaskXml(string text) {
            var xml = new XmlDocument { XmlResolver = null };
            xml.LoadXml(text);
            var ns = new XmlNamespaceManager(xml.NameTable);
            ns.AddNamespace("t", "http://schemas.microsoft.com/windows/2004/02/mit/task");
            const string principal = "/t:Task/t:Principals/t:Principal/";
            var user = xml.SelectSingleNode(principal + "t:UserId", ns);
            var logon = xml.SelectSingleNode(principal + "t:LogonType", ns);
            var level = xml.SelectSingleNode(principal + "t:RunLevel", ns);
            var trigger = xml.SelectSingleNode("/t:Task/t:Triggers/t:LogonTrigger/t:UserId", ns);
            return trigger != null && CurrentPrincipal(trigger.InnerText) &&
                xml.SelectNodes("/t:Task/t:Triggers/*", ns).Count == 1 &&
                xml.SelectNodes("/t:Task/t:Actions/*", ns).Count == 1 &&
                xml.SelectSingleNode("/t:Task/t:Actions/t:Exec", ns) != null &&
                user != null && CurrentPrincipal(user.InnerText) && logon != null && logon.InnerText == "InteractiveToken" &&
                (level == null || level.InnerText == "LeastPrivilege");
        }
        private static string TaskResult(dynamic task) {
            DateTime last = task.LastRunTime;
            return last.Year < 2000 ? "尚无运行记录" : last.ToString("yyyy-MM-dd HH:mm:ss") + " · 0x" + ((int)task.LastTaskResult).ToString("X");
        }
        private static string TaskEnabledSnapshot(dynamic task) {
            var xml = new XmlDocument { XmlResolver = null };
            xml.LoadXml((string)task.Xml);
            var enabled = xml.SelectSingleNode("/*[local-name()='Task']/*[local-name()='Settings']/*[local-name()='Enabled']");
            bool active = enabled == null || enabled.InnerText != "false";
            if (enabled != null) enabled.ParentNode.RemoveChild(enabled);
            string definition = xml.OuterXml;
            string legacy = (active ? "1|" : "0|") + Hash(definition);
            try {
                string acl = (string)task.GetSecurityDescriptor(4);
                if (!String.IsNullOrWhiteSpace(acl))
                    return legacy + "|" + Convert.ToBase64String(Encoding.UTF8.GetBytes(definition))
                        + "|" + Convert.ToBase64String(Encoding.UTF8.GetBytes(acl));
            } catch (COMException) { }
              catch (UnauthorizedAccessException) { }
            return legacy;
        }
        private static bool HasTaskBackup(string snapshot) {
            return snapshot != null && snapshot.Split('|').Length == 4;
        }
        private static bool Matches(Slot slot, string actual, string expected) {
            if (actual == expected) return true;
            if (slot.Kind != "external-task" || actual == null || expected == null) return false;
            var left = actual.Split('|');
            var right = expected.Split('|');
            // Older recovery records stored the enabled state and a definition digest only.
            return (left.Length == 2 || right.Length == 2) && left[0] == right[0] && left[1] == right[1];
        }
        private dynamic FolderForTask(string path) {
            int split = path.LastIndexOf('\\');
            return split <= 0 ? root : scheduler.GetFolder(path.Substring(0, split));
        }
        private void WriteExternalTask(Slot slot, string value) {
            dynamic task = TaskFor(slot.Path);
            if (task != null && !IsCurrentUserTask(task))
                throw new InvalidOperationException("当前任务的所有者或触发器已变更。");
            if (value == null) {
                if (task != null) FolderForTask(slot.Path).DeleteTask(slot.Name, 0);
                return;
            }
            if (task != null) {
                task.Enabled = value.StartsWith("1|", StringComparison.Ordinal);
                return;
            }
            if (!HasTaskBackup(value))
                throw new InvalidOperationException("没有可用于恢复原任务的完整备份。");
            string[] parts = value.Split('|');
            string definition = Encoding.UTF8.GetString(Convert.FromBase64String(parts[2]));
            string acl = Encoding.UTF8.GetString(Convert.FromBase64String(parts[3]));
            if (Hash(definition) != parts[1] || !IsCurrentUserTaskXml(definition))
                throw new InvalidDataException("原任务的恢复记录无法验证。");
            int flags = 2 | 32 | (parts[0] == "0" ? 8 : 0);
            dynamic folder = FolderForTask(slot.Path);
            dynamic restored = folder.RegisterTask(slot.Name, definition, flags, sid, null, 3, null);
            try {
                // Most tasks inherit their ACL. Passing an inherited ACL to RegisterTask turns it
                // into an explicit definition, so restore the XML first and only set a changed ACL.
                if ((string)restored.GetSecurityDescriptor(4) != acl)
                    restored.SetSecurityDescriptor(acl, 16);
                if (!Matches(slot, TaskEnabledSnapshot(restored), value))
                    throw new InvalidOperationException("Windows 未能原样恢复任务来源和权限。");
            } catch {
                folder.DeleteTask(slot.Name, 0);
                throw;
            }
        }

        public Inventory Scan() {
            return Locked(() => {
                var result = new Inventory();
                if (journal.Pending != null) {
                    try { Recover(); }
                    catch (Exception e) { result.Warnings.Add("有一笔未完成的修改：" + e.Message); }
                }
                var entries = new List<Entry>();
                Action<Action, string> scan = (fn, name) => { try { fn(); } catch (Exception e) { result.Warnings.Add(name + "：" + e.Message); } };
                scan(() => {
                    RegistryEntries(entries, RegistryHive.CurrentUser, RegistryView.Registry64, RunPath, true);
                    RegistryEntries(entries, RegistryHive.CurrentUser, RegistryView.Registry64, RunOncePath, false);
                    RegistryEntries(entries, RegistryHive.CurrentUser, RegistryView.Registry64, @"Software\Microsoft\Windows\CurrentVersion\Policies\Explorer\Run", false);
                    foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 }) {
                        RegistryEntries(entries, RegistryHive.LocalMachine, view, RunPath, false);
                        RegistryEntries(entries, RegistryHive.LocalMachine, view, RunOncePath, false);
                    }
                    RegistryEntries(entries, RegistryHive.LocalMachine, RegistryView.Registry64, @"Software\Microsoft\Windows\CurrentVersion\Policies\Explorer\Run", false);
                }, "部分注册表启动项不可读");
                scan(() => {
                    dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell", true));
                    try {
                        Links(entries, userStartup, true, true, shell, 0);
                        Links(entries, allStartup, true, false, shell, 0);
                        Links(entries, Environment.GetFolderPath(Environment.SpecialFolder.Programs), false, true, shell, 0);
                        Links(entries, Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms), false, false, shell, 0);
                    } finally { Marshal.FinalReleaseComObject(shell); }
                }, "部分快捷方式不可读");
                scan(() => { if (root != null) ReadTasks(root, entries); }, "部分计划任务不可读");
                scan(() => Packaged(entries), "部分打包应用不可读");
                scan(() => Services(entries), "部分系统服务不可读");
                scan(() => {
                    Catalog(entries, RegistryHive.CurrentUser, RegistryView.Registry64);
                    Catalog(entries, RegistryHive.LocalMachine, RegistryView.Registry64);
                    Catalog(entries, RegistryHive.LocalMachine, RegistryView.Registry32);
                }, "部分安装目录不可读");
                var namedExecutables = entries.Where(x => x.Catalog && !String.IsNullOrEmpty(x.Executable))
                    .GroupBy(x => x.Name.Trim(), StringComparer.CurrentCultureIgnoreCase)
                    .Select(x => new { Name = x.Key, Paths = x.Select(y => y.Executable).Distinct(StringComparer.OrdinalIgnoreCase).ToArray() })
                    .Where(x => x.Paths.Length == 1)
                    .ToDictionary(x => x.Name, x => x.Paths[0], StringComparer.CurrentCultureIgnoreCase);
                foreach (var source in entries.Where(x => x.Source == "已安装应用" && String.IsNullOrEmpty(x.Executable))) {
                    string executable;
                    if (namedExecutables.TryGetValue(source.Name.Trim(), out executable)) source.Executable = executable;
                }
                foreach (var source in entries) source.Technical = TechnicalSource(source);
                var groups = new Dictionary<string, App>(StringComparer.OrdinalIgnoreCase);

                foreach (var entry in entries.OrderBy(x => x.Catalog).ThenBy(x => x.System).ThenByDescending(x => x.Enabled)) {
                    // Shared service hosts and task handlers are shown as separate records.
                    string id = String.IsNullOrWhiteSpace(entry.Executable) || entry.Source == "自动服务" || entry.Source == "驱动程序"
                        ? Hash((entry.Source == "已安装应用" ? entry.Name : entry.Source + "|" + entry.Location)).Substring(0, 24)
                        : AppId(entry.Executable);
                    App app;
                    if (!groups.TryGetValue(id, out app)) {
                        app = new App { Id = id, Name = entry.Name, Executable = entry.Executable, Arguments = entry.Arguments, WorkingDirectory = entry.WorkingDirectory };
                        groups.Add(id, app);
                    }
                    if (!app.Entries.Any(x => x.Location == entry.Location && x.Executable == entry.Executable && x.Source == entry.Source))
                        app.Entries.Add(entry);
                }
                foreach (var entry in journal.History) {
                    App app;
                    if (!groups.TryGetValue(entry.AppId, out app)) {
                        app = new App { Id = entry.AppId, Name = entry.Name, Executable = entry.Executable,
                            Arguments = entry.Arguments, WorkingDirectory = entry.WorkingDirectory };
                        groups.Add(app.Id, app);
                    }

                }
                foreach (var history in journal.History.GroupBy(x => x.AppId, StringComparer.OrdinalIgnoreCase)) {
                    var app = groups[history.Key];
                    app.CanRestore = OriginalChanges(app).Count != 0;
                    app.LastChange = history.Last().Label;
                    if (app.OnlyCatalog && app.CanRestore)
                        app.ExecutableAvailable = !String.IsNullOrEmpty(app.Executable) && File.Exists(app.Executable);
                }
                foreach (var app in groups.Values) {
                    var catalog = app.Entries.FirstOrDefault(x => x.Catalog && !x.Technical && x.Source == "已安装应用");
                    if (catalog == null) catalog = app.Entries.FirstOrDefault(x => x.Catalog && !x.Technical);
                    if (catalog != null && app.HasUserStartup && !app.Missing && !String.IsNullOrEmpty(catalog.Executable)) app.Name = Regex.Replace(catalog.Name, @"(?i)\s+\d+(?:\.\d+){1,4}(?:\s*\((?:x86|x64|32-bit|64-bit)\))?$", "");
                    if (app.Name == "OpenAI.Codex") app.Name = "ChatGPT / Codex";
                    if (app.Name == "Microsoft.WindowsTerminal") app.Name = "Windows 终端";
                    if (app.Name == "MSTeams") app.Name = "Microsoft Teams";
                    if (app.Name.StartsWith("com.", StringComparison.OrdinalIgnoreCase) && app.Name.Contains("."))
                        app.Name = app.Name.Substring(app.Name.LastIndexOf('.') + 1);
                }
                result.Apps = groups.Values.OrderBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
                result.Warnings.AddRange(warnings.Distinct());
                result.LastEdit = journal.History.LastOrDefault() == null ? null : journal.History.Last().Label;
                return result;
            });
        }

        private static bool TechnicalSource(Entry entry) {
            if (entry.Source == "自动服务" || entry.Source == "驱动程序" || SystemPath(entry.Executable)) return true;
            if (entry.Source == "计划任务" && (entry.Location ?? "").StartsWith(@"\Microsoft\", StringComparison.OrdinalIgnoreCase)) return true;
            if (entry.Source == "打包应用启动任务" && (entry.Name.StartsWith("MicrosoftWindows.", StringComparison.OrdinalIgnoreCase) ||
                entry.Name == "Microsoft.YourPhone" || entry.Name == "Microsoft.CommandPalette")) return true;
            return entry.Catalog && Regex.IsMatch(entry.Name,
                @"^(Microsoft\s+(?:Visual C\+\+|\.NET|Windows Desktop Runtime|ASP\.NET|Windows SDK|Update)|oneAPI\s+Level\s+Zero)",
                RegexOptions.IgnoreCase);
        }

        private static string KeySnapshot(RegistryKey key, string name) {
            var value = RegValue(key, name) as string;
            if (value == null) {
                if (key != null && key.GetValueNames().Contains(name, StringComparer.OrdinalIgnoreCase))
                    throw new InvalidOperationException("启动项的数据类型已改变。");
                return null;
            }
            var kind = key.GetValueKind(name);
            if (kind != RegistryValueKind.String && kind != RegistryValueKind.ExpandString)
                throw new InvalidOperationException("启动项的数据类型不受支持。");
            return (kind == RegistryValueKind.ExpandString ? "E|" : "S|") + value;
        }
        private void CheckSlot(Slot slot) {
            if (slot == null) throw new InvalidDataException("缺少启动来源。");
            if (slot.Kind == "registry" && slot.Path == RunPath && !String.IsNullOrEmpty(slot.Name)) return;
            if (slot.Kind == "shortcut" && !String.IsNullOrEmpty(userStartup) &&
                String.Equals(System.IO.Path.GetDirectoryName(slot.Path), userStartup, StringComparison.OrdinalIgnoreCase) &&
                String.Equals(System.IO.Path.GetExtension(slot.Path), ".lnk", StringComparison.OrdinalIgnoreCase) &&
                (File.GetAttributes(userStartup) & FileAttributes.ReparsePoint) == 0 &&
                (!File.Exists(slot.Path) || (File.GetAttributes(slot.Path) & FileAttributes.ReparsePoint) == 0)) return;
            if (slot.Kind == "managed-task" && slot.Name != null && slot.Path == "\\" + slot.Name &&
                Regex.IsMatch(slot.Name, "^" + Regex.Escape(TaskPrefix) + "[a-f0-9]{24}$")) return;
            if (slot.Kind == "external-task" && slot.Path != null && slot.Path.StartsWith("\\", StringComparison.Ordinal) &&
                !slot.Path.StartsWith(@"\Microsoft\", StringComparison.OrdinalIgnoreCase) && slot.Path.IndexOf("..", StringComparison.Ordinal) < 0 && slot.Name == slot.Path.Substring(slot.Path.LastIndexOf('\\') + 1)) return;
            throw new InvalidDataException("此启动来源不允许修改。");
        }
        private dynamic TaskFor(string path) {
            if (root == null) throw new InvalidOperationException("Windows 任务计划程序不可用。");
            try {
                int split = path.LastIndexOf('\\');
                return (split <= 0 ? root : scheduler.GetFolder(path.Substring(0, split))).GetTask(path.Substring(split + 1));
            } catch (FileNotFoundException) { return null; }
              catch (DirectoryNotFoundException) { return null; }
              catch (COMException e) { if (MissingCom(e)) return null; throw; }
        }
        private string Read(Slot slot) {
            CheckSlot(slot);
            if (slot.Kind == "registry")
                using (var key = Registry.CurrentUser.OpenSubKey(slot.Path)) return KeySnapshot(key, slot.Name);
            if (slot.Kind == "shortcut") return File.Exists(slot.Path) ? Convert.ToBase64String(File.ReadAllBytes(slot.Path)) : null;
            dynamic task = TaskFor(slot.Path);
            if (task == null) return null;
            if (slot.Kind == "managed-task") return Json(OwnRule(task));
            if (!IsCurrentUserTask(task))
                throw new InvalidOperationException("启动任务的所有者或触发器已变更。");
            return TaskEnabledSnapshot(task);
        }
        private void Write(Slot slot, string value) {
            CheckSlot(slot);
            if (slot.Kind == "registry") {
                using (var key = Registry.CurrentUser.CreateSubKey(slot.Path)) {
                    if (value == null) key.DeleteValue(slot.Name, false);
                    else key.SetValue(slot.Name, value.Substring(2), value.StartsWith("E|") ? RegistryValueKind.ExpandString : RegistryValueKind.String);
                }
            } else if (slot.Kind == "shortcut") {
                if (value == null) File.Delete(slot.Path);
                else {
                    byte[] bytes = Convert.FromBase64String(value);
                    if (bytes.Length < 76 || bytes.Length > 1048576 || BitConverter.ToInt32(bytes, 0) != 76)
                        throw new InvalidDataException("恢复记录不是有效快捷方式。");
                    using (var stream = new FileStream(slot.Path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                        stream.Write(bytes, 0, bytes.Length);
                }
            } else if (slot.Kind == "managed-task") {
                if (value == null) root.DeleteTask(slot.Name, 0);
                else RegisterRule(slot.Name, FromJson<Rule>(value));
            } else WriteExternalTask(slot, value);
        }

        private void ValidateRule(Rule rule, bool requireFile) {
            if (rule == null || !IsExe(rule.Executable) || !System.IO.Path.IsPathRooted(rule.Executable) || SystemPath(rule.Executable) ||
                (requireFile && (!File.Exists(rule.Executable) || (!String.IsNullOrWhiteSpace(rule.WorkingDirectory) && (!System.IO.Path.IsPathRooted(rule.WorkingDirectory) || !Directory.Exists(rule.WorkingDirectory))))) ||
                (rule.Mode != "now" && rule.Mode != "delay" && rule.Mode != "idle") ||
                rule.Seconds < 0 || (rule.Mode != "delay" && rule.Seconds != 0) || (rule.Mode == "delay" && rule.Seconds == 0))
                throw new InvalidOperationException("请选一个可用的普通应用，并检查启动规则。");
        }
        private void RegisterRule(string name, Rule rule) {
            ValidateRule(rule, false);
            dynamic def = scheduler.NewTask(0);
            def.RegistrationInfo.Author = "Windows Startup Manager";
            def.RegistrationInfo.Description = Marker + Convert.ToBase64String(Encoding.UTF8.GetBytes(Json(rule)));
            def.Principal.UserId = sid;
            def.Principal.LogonType = 3;
            def.Principal.RunLevel = 0;
            dynamic settings = def.Settings;
            settings.Enabled = true;
            settings.AllowDemandStart = true;
            settings.DisallowStartIfOnBatteries = false;
            settings.StopIfGoingOnBatteries = false;
            settings.ExecutionTimeLimit = "PT0S";
            settings.MultipleInstances = 2;
            settings.RunOnlyIfIdle = rule.Mode == "idle";
            settings.IdleSettings.StopOnIdleEnd = false;
            settings.IdleSettings.RestartOnIdle = false;
            dynamic trigger = def.Triggers.Create(9);
            trigger.UserId = sid;
            trigger.Delay = XmlConvert.ToString(TimeSpan.FromSeconds(rule.Seconds));
            trigger.Enabled = true;
            dynamic action = def.Actions.Create(0);
            action.Path = rule.Executable;
            action.Arguments = rule.Arguments ?? "";
            if (!String.IsNullOrEmpty(rule.WorkingDirectory)) action.WorkingDirectory = rule.WorkingDirectory;
            root.RegisterTaskDefinition(name, def, 6 | 32, sid, null, 3, null);
        }
        private void Recover() {
            if (journal.Pending == null) return;
            foreach (var change in journal.Pending.Changes.AsEnumerable().Reverse()) {
                string current = Read(change.Slot);
                if (Matches(change.Slot, current, change.Before)) continue;
                if (!Matches(change.Slot, current, change.After)) throw new InvalidOperationException("启动来源在外部发生变化，自动恢复已暂停：" + change.Slot.Id);
                Write(change.Slot, change.Before);
            }
            journal.Pending = null;
            Save();
        }
        private void Commit(Edit edit, bool undo) {
            if (journal.Pending != null) Recover();
            edit.Changes.RemoveAll(x => x.Before == x.After);
            if (edit.Changes.Count == 0) return;
            foreach (var change in edit.Changes) {
                if (!Matches(change.Slot, Read(change.Slot), change.Before)) throw new InvalidOperationException("启动项已在外部改变，请刷新后重试。");
            }
            journal.Pending = edit;
            try { Save(); } catch { journal.Pending = null; throw; }
            try {
                foreach (var change in edit.Changes) {
                    if (!Matches(change.Slot, Read(change.Slot), change.Before)) throw new InvalidOperationException("应用修改时检测到外部变化。");
                    Write(change.Slot, change.After);
                    if (!Matches(change.Slot, Read(change.Slot), change.After)) throw new InvalidOperationException("写入后的系统状态校验失败。");
                }
                Edit removed = null;
                if (undo) {
                    removed = journal.History.Last();
                    journal.History.RemoveAt(journal.History.Count - 1);
                } else journal.History.Add(edit);
                journal.Pending = null;
                try { Save(); } catch {
                    if (undo) journal.History.Add(removed);
                    else journal.History.RemoveAt(journal.History.Count - 1);
                    journal.Pending = edit;
                    throw;
                }
            } catch (Exception error) {
                try { Recover(); }
                catch (Exception recovery) {
                    throw new InvalidOperationException("修改未完成，恢复也遇到问题。请保留 data 文件夹。"
                        + Environment.NewLine + error.Message + Environment.NewLine + recovery.Message, error);
                }
                throw new InvalidOperationException("修改未完成，已恢复原设置。" + Environment.NewLine + error.Message, error);
            }
        }
        private static Edit NewEdit(App app, string label) {
            return new Edit { AppId = app.Id, Name = app.Name, Executable = app.Executable,
                Arguments = app.Arguments, WorkingDirectory = app.WorkingDirectory, Label = app.Name + " · " + label };
        }
        private static Change Reversal(Change change) {
            return new Change { Slot = change.Slot, Before = change.After, After = change.Before };
        }
        private static Change Disable(Entry entry) {
            return new Change { Slot = entry.Slot, Before = entry.Snapshot,
                After = entry.Slot.Kind == "external-task" ? "0" + entry.Snapshot.Substring(1) : null };
        }
        private static bool SameLaunch(Entry entry, Rule rule) {
            string currentArgs = (entry.Arguments ?? "").Trim();
            string nextArgs = (rule.Arguments ?? "").Trim();
            string folder = System.IO.Path.GetDirectoryName(rule.Executable);
            string currentDirectory = String.IsNullOrWhiteSpace(entry.WorkingDirectory) ? folder : entry.WorkingDirectory;
            string nextDirectory = String.IsNullOrWhiteSpace(rule.WorkingDirectory) ? folder : rule.WorkingDirectory;
            return currentArgs == nextArgs && String.Equals(currentDirectory.TrimEnd('\\'), nextDirectory.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
        }
        public void SetRule(App app, Rule rule) {
            Locked(() => {
                bool off = rule.Mode == "off";
                if (!off) {
                    if (String.IsNullOrWhiteSpace(rule.WorkingDirectory) && !String.IsNullOrWhiteSpace(rule.Executable))
                        rule.WorkingDirectory = System.IO.Path.GetDirectoryName(rule.Executable);
                    ValidateRule(rule, true);
                }
                if (app.Entries.Any(x => x.Enabled && !x.Catalog && !x.Writable))
                    throw new InvalidOperationException("此应用有正在启用的只读启动来源。请先在原应用设置中关闭该入口。");
                var originals = app.Entries.Where(x => x.Enabled && x.Writable && !x.Managed && x.Slot != null).ToList();
                if (!off && originals.Count > 1 && originals.Any(x => !SameLaunch(x, rule)))
                    throw new InvalidOperationException("现有入口使用了不同的参数或工作目录。请先核对来源，以免改变程序的启动方式。");
                var edit = NewEdit(app, off ? "关闭启动" : rule.Mode == "idle" ? "空闲时启动" : rule.Mode == "delay" ? "延迟 " + rule.Seconds + " 秒" : "登录时启动");
                var name = TaskPrefix + app.Id;
                var own = new Slot { Kind = "managed-task", Name = name, Path = "\\" + name };
                var existing = app.Entries.FirstOrDefault(x => x.Managed && x.Slot != null && x.Slot.Path == own.Path);
                if (!off && AppId(rule.Executable) != app.Id) throw new InvalidOperationException("请从列表重新选择此应用。");
                // Create or replace the verified task before removing working startup sources.
                if (!off || existing != null)
                    edit.Changes.Add(new Change { Slot = own, Before = existing == null ? null : existing.Snapshot, After = off ? null : Json(rule) });
                edit.Changes.AddRange(originals.Select(Disable));
                Commit(edit, false);
                return true;
            });
        }
        public void Cleanup(App app) {
            Locked(() => {
                var edit = NewEdit(app, "清理失效入口");
                foreach (var entry in app.Entries.Where(x => x.Cleanable && x.Slot != null)) {
                    if (!IsSafeMissing(entry.Executable)) throw new InvalidOperationException("目标现在可用或磁盘状态已变化，请刷新。");
                    edit.Changes.Add(new Change { Slot = entry.Slot, Before = entry.Snapshot, After = null });
                }
                if (edit.Changes.Count == 0) throw new InvalidOperationException("没有可确认清理的失效入口。");
                Commit(edit, false);
                return true;
            });
        }
        private List<Change> OriginalChanges(App app) {
            var history = journal.History.Where(x => x.AppId == app.Id).SelectMany(x => x.Changes)
                .GroupBy(x => x.Slot.Id, StringComparer.OrdinalIgnoreCase);
            return history.Select(x => new Change { Slot = x.Last().Slot, Before = x.Last().After, After = x.First().Before })
                .Where(x => x.Before != x.After).OrderBy(x => x.Slot.Kind == "managed-task" ? 1 : 0).ToList();
        }
        public void Restore(App app) {
            Locked(() => {
                var edit = NewEdit(app, "恢复原始设置");
                edit.Changes = OriginalChanges(app);
                Commit(edit, false);
                return true;
            });
        }
        public void Undo() {
            Locked(() => {
                if (journal.History.Count == 0) return false;
                var last = journal.History.Last();
                var edit = new Edit { AppId = last.AppId, Name = last.Name, Label = "撤销 · " + last.Label };
                edit.Changes = last.Changes.AsEnumerable().Reverse().Select(Reversal).ToList();
                Commit(edit, true);
                return true;
            });
        }
        public void TestLaunch(Rule rule) {
            if (!IsExe(rule.Executable) || !File.Exists(rule.Executable) || SystemPath(rule.Executable))
                throw new InvalidOperationException("请选择一个可启动的普通应用。");
            if (!String.IsNullOrWhiteSpace(rule.WorkingDirectory) && !Directory.Exists(rule.WorkingDirectory))
                throw new InvalidOperationException("工作目录不存在。");
            var process = Process.Start(new ProcessStartInfo(rule.Executable, rule.Arguments ?? "") {
                WorkingDirectory = String.IsNullOrWhiteSpace(rule.WorkingDirectory) ? System.IO.Path.GetDirectoryName(rule.Executable) : rule.WorkingDirectory,
                UseShellExecute = false
            });
            if (process != null) process.Dispose();
        }
    }
}
