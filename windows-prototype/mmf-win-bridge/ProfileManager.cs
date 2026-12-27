using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace MmfWinBridge
{
    // Manages named configuration profiles persisted as .ini files under
    // %AppData%\MacMouseFix\profiles\<SafeName>.ini, plus JSON import/export.
    // The built-in "Default" profile maps directly to/from active config.ini.
    public sealed class ProfileManager
    {
        public const string DefaultProfileName = "Default";
        public const int MaxProfileNameLength = 64;

        private const long MaxImportJsonBytes = 4 * 1024 * 1024;
        private static readonly object ProfileLock = new object();

        private static readonly string[] ReservedWindowsNames = new string[]
        {
            "CON", "PRN", "AUX", "NUL",
            "COM0", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
            "LPT0", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
        };

        private readonly string _profilesDirectory;
        private readonly string _defaultConfigPath;

        public ProfileManager()
            : this(DefaultProfilesDirectory, MmfConfig.ConfigPath)
        {
        }

        public ProfileManager(string profilesDirectory, string defaultConfigPath)
        {
            if (string.IsNullOrEmpty(profilesDirectory))
            {
                throw new ArgumentException("Profiles directory cannot be empty.", "profilesDirectory");
            }
            if (string.IsNullOrEmpty(defaultConfigPath))
            {
                throw new ArgumentException("Default config path cannot be empty.", "defaultConfigPath");
            }
            _profilesDirectory = profilesDirectory;
            _defaultConfigPath = defaultConfigPath;
        }

        public static string DefaultProfilesDirectory
        {
            get
            {
                string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
                return Path.Combine(Path.Combine(appData, "MacMouseFix"), "profiles");
            }
        }

        public string ProfilesDirectory
        {
            get { return _profilesDirectory; }
        }

        public string DefaultConfigPath
        {
            get { return _defaultConfigPath; }
        }

        public static bool IsDefaultProfileName(string name)
        {
            if (name == null)
            {
                return false;
            }
            return string.Equals(name.Trim(), DefaultProfileName, StringComparison.OrdinalIgnoreCase);
        }

        public static bool IsValidProfileName(string name)
        {
            return SanitizeProfileName(name) != null;
        }

        // Validates and trims a profile name for safe Windows file storage.
        // Rejects null/empty names, path traversal ("..", "/", "\"), control chars,
        // Windows-invalid filename characters, leading/trailing dots, overly long
        // names, and reserved Windows device names (CON, PRN, AUX, NUL, COM0-9, LPT0-9).
        // Returns the trimmed safe name, or null if invalid.
        public static string SanitizeProfileName(string name)
        {
            if (string.IsNullOrEmpty(name))
            {
                return null;
            }
            string trimmed = name.Trim();
            if (trimmed.Length == 0 || trimmed.Length > MaxProfileNameLength)
            {
                return null;
            }
            if (trimmed[0] == '.' || trimmed[trimmed.Length - 1] == '.')
            {
                return null;
            }
            if (trimmed.IndexOf("..", StringComparison.Ordinal) >= 0)
            {
                return null;
            }

            for (int i = 0; i < trimmed.Length; i++)
            {
                char ch = trimmed[i];
                if (ch < 0x20 || ch == 0x7F)
                {
                    return null;
                }
                if (ch == '/' || ch == '\\' || ch == ':' || ch == '*' || ch == '?'
                    || ch == '"' || ch == '<' || ch == '>' || ch == '|')
                {
                    return null;
                }
            }

            // Windows rejects reserved device names even when followed by an extension
            // (e.g., "CON.ini" or "NUL .foo"), so inspect both the full name and the
            // stem before the first dot.
            string stem = trimmed;
            int firstDot = trimmed.IndexOf('.');
            if (firstDot >= 0)
            {
                stem = trimmed.Substring(0, firstDot).TrimEnd(' ');
            }
            if (IsReservedWindowsDeviceName(trimmed) || IsReservedWindowsDeviceName(stem))
            {
                return null;
            }

            return trimmed;
        }

        private static bool IsReservedWindowsDeviceName(string candidate)
        {
            if (string.IsNullOrEmpty(candidate))
            {
                return false;
            }
            for (int i = 0; i < ReservedWindowsNames.Length; i++)
            {
                if (string.Equals(candidate, ReservedWindowsNames[i], StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            return false;
        }

        public string GetProfileFilePath(string name)
        {
            string safe = SanitizeProfileName(name);
            if (safe == null)
            {
                return null;
            }
            if (IsDefaultProfileName(safe))
            {
                return _defaultConfigPath;
            }
            return GetNamedProfilePath(safe);
        }

        public bool ProfileExists(string name)
        {
            string safe = SanitizeProfileName(name);
            if (safe == null)
            {
                return false;
            }
            if (IsDefaultProfileName(safe))
            {
                return true;
            }
            string path = GetNamedProfilePath(safe);
            return path != null && File.Exists(path);
        }

        // Lists all available profiles with "Default" always first, followed by
        // sorted custom profiles found under ProfilesDirectory.
        public List<string> ListProfiles()
        {
            lock (ProfileLock)
            {
                List<string> result = new List<string>();
                result.Add(DefaultProfileName);

                try
                {
                    if (!Directory.Exists(_profilesDirectory))
                    {
                        return result;
                    }

                    string[] files = Directory.GetFiles(_profilesDirectory, "*.ini");
                    List<string> custom = new List<string>();
                    Dictionary<string, bool> seen = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
                    seen[DefaultProfileName] = true;

                    for (int i = 0; i < files.Length; i++)
                    {
                        string file = files[i];
                        if (string.IsNullOrEmpty(file))
                        {
                            continue;
                        }
                        string rawName = Path.GetFileNameWithoutExtension(file);
                        string safe = SanitizeProfileName(rawName);
                        if (safe == null || seen.ContainsKey(safe))
                        {
                            continue;
                        }
                        seen[safe] = true;
                        custom.Add(safe);
                    }

                    custom.Sort(StringComparer.OrdinalIgnoreCase);
                    for (int i = 0; i < custom.Count; i++)
                    {
                        result.Add(custom[i]);
                    }
                }
                catch (Exception)
                {
                    // Return at least Default if directory enumeration fails.
                }

                return result;
            }
        }

        public bool SaveProfile(string name, MmfConfig cfg)
        {
            if (cfg == null)
            {
                return false;
            }
            string safe = SanitizeProfileName(name);
            if (safe == null)
            {
                return false;
            }

            lock (ProfileLock)
            {
                try
                {
                    MmfConfig snapshot = cfg.Clone();
                    if (IsDefaultProfileName(safe))
                    {
                        snapshot.ActiveProfileName = DefaultProfileName;
                        snapshot.SaveTo(_defaultConfigPath);
                        return true;
                    }

                    string path = GetNamedProfilePath(safe);
                    if (path == null)
                    {
                        return false;
                    }
                    if (!Directory.Exists(_profilesDirectory))
                    {
                        Directory.CreateDirectory(_profilesDirectory);
                    }
                    snapshot.ActiveProfileName = safe;
                    snapshot.SaveTo(path);
                    return true;
                }
                catch (Exception)
                {
                    return false;
                }
            }
        }

        public bool LoadProfile(string name, out MmfConfig cfg)
        {
            cfg = null;
            string safe = SanitizeProfileName(name);
            if (safe == null)
            {
                return false;
            }

            lock (ProfileLock)
            {
                try
                {
                    if (IsDefaultProfileName(safe))
                    {
                        MmfConfig loadedDefault = File.Exists(_defaultConfigPath)
                            ? MmfConfig.LoadFrom(_defaultConfigPath)
                            : null;
                        if (loadedDefault == null)
                        {
                            loadedDefault = MmfConfig.CreateDefault();
                        }
                        loadedDefault.ActiveProfileName = DefaultProfileName;
                        cfg = loadedDefault;
                        return true;
                    }

                    string path = GetNamedProfilePath(safe);
                    if (path == null || !File.Exists(path))
                    {
                        return false;
                    }

                    MmfConfig loaded = MmfConfig.LoadFrom(path);
                    if (loaded == null)
                    {
                        return false;
                    }
                    loaded.ActiveProfileName = safe;
                    cfg = loaded;
                    return true;
                }
                catch (Exception)
                {
                    cfg = null;
                    return false;
                }
            }
        }

        public bool DeleteProfile(string name)
        {
            string safe = SanitizeProfileName(name);
            if (safe == null || IsDefaultProfileName(safe))
            {
                return false;
            }

            lock (ProfileLock)
            {
                try
                {
                    string path = GetNamedProfilePath(safe);
                    if (path == null || !File.Exists(path))
                    {
                        return false;
                    }
                    File.Delete(path);
                    return true;
                }
                catch (Exception)
                {
                    return false;
                }
            }
        }

        public bool RenameProfile(string oldName, string newName)
        {
            string safeOld = SanitizeProfileName(oldName);
            string safeNew = SanitizeProfileName(newName);
            if (safeOld == null || safeNew == null)
            {
                return false;
            }
            if (IsDefaultProfileName(safeOld) || IsDefaultProfileName(safeNew))
            {
                return false;
            }

            lock (ProfileLock)
            {
                try
                {
                    string srcPath = GetNamedProfilePath(safeOld);
                    string dstPath = GetNamedProfilePath(safeNew);
                    if (srcPath == null || dstPath == null || !File.Exists(srcPath))
                    {
                        return false;
                    }

                    if (string.Equals(safeOld, safeNew, StringComparison.Ordinal))
                    {
                        return true;
                    }

                    bool caseOnlyRename = string.Equals(safeOld, safeNew, StringComparison.OrdinalIgnoreCase);
                    if (!caseOnlyRename && File.Exists(dstPath))
                    {
                        return false;
                    }

                    MmfConfig loaded = MmfConfig.LoadFrom(srcPath);
                    if (caseOnlyRename)
                    {
                        string tempPath = Path.Combine(
                            _profilesDirectory,
                            ".mmf_rename_" + Guid.NewGuid().ToString("N") + ".tmp");
                        File.Move(srcPath, tempPath);
                        try
                        {
                            File.Move(tempPath, dstPath);
                        }
                        catch (Exception)
                        {
                            try
                            {
                                if (File.Exists(tempPath) && !File.Exists(srcPath))
                                {
                                    File.Move(tempPath, srcPath);
                                }
                            }
                            catch (Exception)
                            {
                            }
                            return false;
                        }
                        if (loaded != null)
                        {
                            loaded.ActiveProfileName = safeNew;
                            loaded.SaveTo(dstPath);
                        }
                        return true;
                    }

                    if (loaded != null)
                    {
                        loaded.ActiveProfileName = safeNew;
                        loaded.SaveTo(dstPath);
                        File.Delete(srcPath);
                    }
                    else
                    {
                        File.Move(srcPath, dstPath);
                    }
                    return true;
                }
                catch (Exception)
                {
                    return false;
                }
            }
        }

        public bool DuplicateProfile(string src, string dst)
        {
            string safeSrc = SanitizeProfileName(src);
            string safeDst = SanitizeProfileName(dst);
            if (safeSrc == null || safeDst == null)
            {
                return false;
            }
            if (IsDefaultProfileName(safeDst))
            {
                return false;
            }
            if (string.Equals(safeSrc, safeDst, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            lock (ProfileLock)
            {
                try
                {
                    string dstPath = GetNamedProfilePath(safeDst);
                    if (dstPath == null || File.Exists(dstPath))
                    {
                        return false;
                    }

                    MmfConfig loaded;
                    if (!LoadProfile(safeSrc, out loaded) || loaded == null)
                    {
                        return false;
                    }
                    return SaveProfile(safeDst, loaded);
                }
                catch (Exception)
                {
                    return false;
                }
            }
        }

        public bool ExportProfileJson(MmfConfig cfg, string path)
        {
            if (cfg == null || string.IsNullOrEmpty(path))
            {
                return false;
            }

            lock (ProfileLock)
            {
                try
                {
                    string fullPath = Path.GetFullPath(path);
                    string dir = Path.GetDirectoryName(fullPath);
                    if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                    {
                        Directory.CreateDirectory(dir);
                    }

                    string json = cfg.ExportToJson();
                    string tmp = fullPath + ".tmp";
                    File.WriteAllText(tmp, json, new UTF8Encoding(false));

                    if (File.Exists(fullPath))
                    {
                        string bak = fullPath + ".bak";
                        try
                        {
                            File.Replace(tmp, fullPath, bak, true);
                            try { if (File.Exists(bak)) File.Delete(bak); } catch (Exception) { }
                        }
                        catch (Exception)
                        {
                            File.Delete(fullPath);
                            File.Move(tmp, fullPath);
                        }
                    }
                    else
                    {
                        File.Move(tmp, fullPath);
                    }
                    return true;
                }
                catch (Exception)
                {
                    return false;
                }
            }
        }

        public bool ImportProfileJson(string path, out MmfConfig cfg, out string error)
        {
            cfg = null;
            error = null;

            if (string.IsNullOrEmpty(path))
            {
                error = "Import file path is empty.";
                return false;
            }

            lock (ProfileLock)
            {
                try
                {
                    string fullPath = Path.GetFullPath(path);
                    if (!File.Exists(fullPath))
                    {
                        error = "Import file does not exist.";
                        return false;
                    }

                    FileInfo info = new FileInfo(fullPath);
                    if (info.Length > MaxImportJsonBytes)
                    {
                        error = "Import file exceeds maximum allowed size (4 MB).";
                        return false;
                    }

                    string json = File.ReadAllText(fullPath, Encoding.UTF8);
                    MmfConfig imported = MmfConfig.ImportFromJson(json, out error);
                    if (imported == null)
                    {
                        if (string.IsNullOrEmpty(error))
                        {
                            error = "Failed to import profile JSON.";
                        }
                        return false;
                    }

                    cfg = imported;
                    error = null;
                    return true;
                }
                catch (Exception ex)
                {
                    cfg = null;
                    error = "Failed to read import file: " + ex.Message;
                    return false;
                }
            }
        }

        private string GetNamedProfilePath(string safeName)
        {
            if (string.IsNullOrEmpty(safeName))
            {
                return null;
            }
            try
            {
                string baseDir = Path.GetFullPath(_profilesDirectory);
                string baseDirWithSep = baseDir.EndsWith(Path.DirectorySeparatorChar.ToString(), StringComparison.Ordinal)
                    || baseDir.EndsWith(Path.AltDirectorySeparatorChar.ToString(), StringComparison.Ordinal)
                    ? baseDir
                    : (baseDir + Path.DirectorySeparatorChar);

                string candidate = Path.GetFullPath(Path.Combine(baseDir, safeName + ".ini"));
                if (!candidate.StartsWith(baseDirWithSep, StringComparison.OrdinalIgnoreCase))
                {
                    return null;
                }
                return candidate;
            }
            catch (Exception)
            {
                return null;
            }
        }
    }
}
