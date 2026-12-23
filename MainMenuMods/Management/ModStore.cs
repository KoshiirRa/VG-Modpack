using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using BepInEx;

namespace MainMenuMods
{
    internal sealed class InstalledMod
    {
        public string RelativePath { get; }
        public PluginMetadata[] Plugins { get; }
        public bool Enabled { get; }
        public bool Conflict { get; }
        public bool IsManager => Plugins.Any(plugin => plugin.Guid == ModStore.ManagerGuid);

        public InstalledMod(string relativePath, PluginMetadata[] plugins, bool enabled, bool conflict)
        {
            RelativePath = relativePath;
            Plugins = plugins;
            Enabled = enabled;
            Conflict = conflict;
        }
    }

    internal sealed class ModRequest
    {
        public string RelativePath { get; }
        public bool Enable { get; }
        public string Digest { get; }
        public string Error { get; }

        public ModRequest(string relativePath, bool enable, string digest, string error = "")
        {
            RelativePath = relativePath;
            Enable = enable;
            Digest = digest;
            Error = error;
        }

        public string[] ToLines() => new[]
        {
            Convert.ToBase64String(Encoding.UTF8.GetBytes(RelativePath)),
            Enable ? "enable" : "disable", Digest, Error
        };
    }

    internal sealed class ModStore
    {
        public const string ManagerGuid = "com.koshiirra.vanguardgalaxy.mainmenumods";
        public const string CustomOutpostsGuid = "CustomOutposts";

        /// <summary>
        /// What to do before a disable takes effect. Mods that keep data in saves can lose it if the game
        /// re-saves without them, so every disable asks for a backup; CustomOutposts also holds Recycler items
        /// that only the mod can hand back.
        /// </summary>
        public static string DisableWarning(InstalledMod mod)
        {
            if (mod == null || mod.IsManager) return "";
            string warning = "Back up your saves before loading one without this mod.";
            if (mod.Plugins.Any(plugin => plugin.Guid == CustomOutpostsGuid))
                warning += " Empty every Recycler queue first (Return All Held Items, or Recycler.Safety PrepareForUninstall), then save.";
            return warning;
        }
        public const string DisabledSuffix = ".vgmod-disabled";
        public const string ReadyKey = "VG-Modpack.MainMenuMods.Preloader.v1";
        private const string RequestSuffix = ".request";
        private static readonly bool Windows = Path.DirectorySeparatorChar == '\\';
        public static readonly StringComparer PathComparer = Windows ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        private readonly string _plugins;
        private readonly string _queue;

        public ModStore(string plugins, string queue)
        {
            _plugins = Path.GetFullPath(plugins);
            _queue = Path.GetFullPath(queue);
        }

        public static ModStore ForBepInEx() => new ModStore(Paths.PluginPath,
            Path.Combine(Paths.ConfigPath, "MainMenuMods", "pending-v1"));

        public InstalledMod[] Scan(Action<string> warn)
        {
            if (!Directory.Exists(_plugins))
                return Array.Empty<InstalledMod>();

            var options = new EnumerationOptions
            {
                RecurseSubdirectories = true,
                IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.ReparsePoint
            };
            var rows = new List<InstalledMod>();
            foreach (string file in Directory.EnumerateFiles(_plugins, "*", options))
            {
                bool disabled = file.EndsWith(".dll" + DisabledSuffix, StringComparison.OrdinalIgnoreCase);
                if (!disabled && !file.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                    continue;

                try
                {
                    string original = disabled ? file.Substring(0, file.Length - DisabledSuffix.Length) : file;
                    string relative = Path.GetRelativePath(_plugins, original).Replace(Path.DirectorySeparatorChar, '/');
                    string path = Resolve(relative);
                    string counterpart = disabled ? path : path + DisabledSuffix;
                    bool conflict = File.Exists(counterpart) || Directory.Exists(counterpart);
                    // Prefer the active file's row if both files contain plugins.
                    if (disabled && File.Exists(path) && PluginMetadata.Read(path).Length > 0)
                        continue;

                    var plugins = PluginMetadata.Read(file);
                    if (plugins.Length > 0)
                        rows.Add(new InstalledMod(relative, plugins, !disabled, conflict));
                }
                catch (Exception ex) when (IsFileError(ex))
                {
                    warn($"Could not inspect {Path.GetFileName(file)}: {ex.Message}");
                }
            }
            return rows.OrderBy(row => row.Plugins[0].Name, StringComparer.OrdinalIgnoreCase)
                .ThenBy(row => row.RelativePath, PathComparer).ToArray();
        }

        public Dictionary<string, ModRequest> ReadRequests()
        {
            var requests = new Dictionary<string, ModRequest>(PathComparer);
            if (!Directory.Exists(_queue))
                return requests;

            using var queueLock = LockQueue();
            foreach (var path in Directory.EnumerateFiles(_queue, "*" + RequestSuffix))
            {
                try
                {
                    var request = ReadRequest(path);
                    requests.Add(request.RelativePath, request);
                }
                catch (Exception ex) when (IsFileError(ex))
                {
                    // An invalid record is reported by the preloader and cannot control a DLL.
                }
            }
            return requests;
        }

        public void Queue(InstalledMod mod)
        {
            string path = Resolve(mod.RelativePath);
            string source = mod.Enabled ? path : path + DisabledSuffix;
            string destination = mod.Enabled ? path + DisabledSuffix : path;
            using var queueLock = LockQueue();
            EnsurePlainFile(source);
            EnsureAbsent(destination);
            ValidatePlugin(source);
            var request = new ModRequest(mod.RelativePath, !mod.Enabled, HashFile(source));
            WriteRequest(RequestPath(mod.RelativePath), request, false);
        }

        public void Cancel(string relative)
        {
            using var queueLock = LockQueue();
            string file = RequestPath(relative);
            EnsureNotLink(file);
            File.Delete(file);
        }

        public void ApplyPending(Action<string> warn)
        {
            if (!Directory.Exists(_queue))
                return;

            using var queueLock = LockQueue();
            foreach (var record in Directory.EnumerateFiles(_queue, "*" + RequestSuffix).ToArray())
            {
                ModRequest request;
                try
                {
                    request = ReadRequest(record);
                }
                catch (Exception ex) when (IsFileError(ex))
                {
                    warn($"Ignoring invalid queued mod change: {ex.Message}");
                    continue;
                }

                if (request.Error.Length != 0)
                    continue; // Cancel the failed request before queuing it again.

                try
                {
                    Apply(request);
                }
                catch (Exception ex) when (IsFileError(ex))
                {
                    warn($"Could not change {request.RelativePath}: {ex.Message}");
                    var failed = new ModRequest(request.RelativePath, request.Enable, request.Digest,
                        ex.Message.Replace('\r', ' ').Replace('\n', ' '));
                    try
                    {
                        WriteRequest(record, failed, true);
                    }
                    catch (Exception writeError) when (IsFileError(writeError))
                    {
                        warn($"Could not record the mod change failure: {writeError.Message}");
                    }
                    continue;
                }

                try
                {
                    File.Delete(record);
                }
                catch (Exception ex) when (IsFileError(ex))
                {
                    warn($"Mod changed, but the completed request could not be cleared: {ex.Message}");
                }
            }
        }

        private void Apply(ModRequest request)
        {
            string path = Resolve(request.RelativePath);
            string source = request.Enable ? path + DisabledSuffix : path;
            string destination = request.Enable ? path : path + DisabledSuffix;
            EnsureNotLink(source);
            EnsureNotLink(destination);

            // A previous process may have exited after moving the DLL, before
            // removing the request. Recognize that move without overwriting.
            if (!File.Exists(source) && File.Exists(destination) && HashFile(destination) == request.Digest)
                return;

            EnsurePlainFile(source);
            EnsureAbsent(destination);
            ValidatePlugin(source);
            if (HashFile(source) != request.Digest)
                throw new IOException("The DLL changed since this request was queued.");
            File.Move(source, destination);
        }

        private string Resolve(string relative)
        {
            if (string.IsNullOrEmpty(relative) || !relative.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ||
                relative.Contains('\\') || relative.Contains(':'))
                throw new IOException("Invalid plugin path.");

            // Check each component before accessing the next, including the DLL
            // itself and its disabled counterpart. Never traverse redirected folders.
            string path = _plugins;
            EnsureNotLink(path);
            foreach (string part in relative.Split('/'))
            {
                if (part.Length == 0 || part == "." || part == ".." ||
                    part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                    (Windows && (part.EndsWith(" ") || part.EndsWith("."))))
                    throw new IOException("Invalid plugin path.");
                path = Path.Combine(path, part);
                EnsureNotLink(path);
            }
            EnsureNotLink(path + DisabledSuffix);
            return path;
        }

        private static void ValidatePlugin(string path)
        {
            var plugins = PluginMetadata.Read(path);
            if (plugins.Length == 0)
                throw new IOException("This file has no BepInEx plugin declarations.");
            if (plugins.Any(plugin => plugin.Guid == ManagerGuid))
                throw new IOException("The Mod Manager must stay enabled.");
        }

        private FileStream LockQueue()
        {
            // The queue stays outside the loader's search directory. An exclusive
            // lock prevents another launch or menu from changing a request mid-apply.
            if (Directory.GetParent(_queue) is DirectoryInfo parent)
                EnsureNotLink(parent.FullName);
            EnsureNotLink(_queue);
            Directory.CreateDirectory(_queue);
            string path = Path.Combine(_queue, "queue.lock");
            EnsureNotLink(path);
            return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }

        private string RequestPath(string relative)
        {
            using var sha = SHA256.Create();
            string pathKey = Windows ? relative.ToUpperInvariant() : relative;
            string key = Hex(sha.ComputeHash(Encoding.UTF8.GetBytes(pathKey)));
            return Path.Combine(_queue, key + RequestSuffix);
        }

        private ModRequest ReadRequest(string path)
        {
            EnsurePlainFile(path);
            if (new FileInfo(path).Length > 16384)
                throw new IOException("Queued mod change is too large.");
            var lines = File.ReadAllLines(path);
            if (lines.Length != 4 || (lines[1] != "enable" && lines[1] != "disable") ||
                lines[2].Length != 64 || lines[2].Any(c => !Uri.IsHexDigit(c)))
                throw new IOException("Invalid queued mod change.");

            string relative = Encoding.UTF8.GetString(Convert.FromBase64String(lines[0]));
            if (!PathComparer.Equals(path, RequestPath(relative)))
                throw new IOException("Queued mod change has an incorrect file name.");
            return new ModRequest(relative, lines[1] == "enable", lines[2], lines[3]);
        }

        private static void WriteRequest(string path, ModRequest request, bool overwrite)
        {
            string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write))
                using (var writer = new StreamWriter(stream, new UTF8Encoding(false)))
                {
                    foreach (string line in request.ToLines())
                        writer.WriteLine(line);
                    writer.Flush();
                    stream.Flush(true);
                }
                EnsureNotLink(path);
                if (overwrite)
                    File.Replace(temporary, path, null);
                else
                    File.Move(temporary, path);
            }
            finally
            {
                File.Delete(temporary);
            }
        }

        private static string HashFile(string path)
        {
            using var sha = SHA256.Create();
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            return Hex(sha.ComputeHash(stream));
        }

        private static string Hex(byte[] bytes) => BitConverter.ToString(bytes).Replace("-", "");

        private static void EnsureAbsent(string path)
        {
            EnsureNotLink(path);
            if (File.Exists(path) || Directory.Exists(path))
                throw new IOException("Both the enabled and disabled file names are occupied.");
        }

        private static void EnsurePlainFile(string path)
        {
            EnsureNotLink(path);
            if (!File.Exists(path))
                throw new IOException("The plugin file no longer exists.");
        }

        private static void EnsureNotLink(string path)
        {
            try
            {
                if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("Linked folders and files cannot be managed.");
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
        }

        public static bool IsFileError(Exception ex) =>
            ex is IOException || ex is UnauthorizedAccessException || ex is FormatException ||
            ex is ArgumentException || ex is NotSupportedException || ex is BadImageFormatException;
    }
}
