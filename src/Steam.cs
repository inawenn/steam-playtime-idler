using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace SteamIdle
{
    /// <summary>Where Steam is installed and who is logged in, read from the registry.</summary>
    static class SteamEnv
    {
        const string Key = @"HKEY_CURRENT_USER\Software\Valve\Steam";

        public static string InstallPath
        {
            get
            {
                string p = Registry.GetValue(Key, "SteamPath", null) as string;
                return p == null ? null : p.Replace('/', '\\');
            }
        }

        static int ReadInt(string key, string name)
        {
            object v = Registry.GetValue(key, name, 0);
            return v is int ? (int)v : 0;
        }

        public static int SteamPid { get { return ReadInt(Key + @"\ActiveProcess", "pid"); } }
        public static uint ActiveAccountId { get { return (uint)ReadInt(Key + @"\ActiveProcess", "ActiveUser"); } }
        public static uint RunningAppId { get { return (uint)ReadInt(Key, "RunningAppID"); } }
    }

    /// <summary>
    /// Minimal binding to the local Steam client (steamclient64.dll that ships with Steam).
    /// Talks to the already logged-in client, so no password is ever involved.
    /// If the SteamAppId environment variable is set when this connects, Steam counts
    /// this process as that game running.
    /// </summary>
    sealed class SteamConnection : IDisposable
    {
        [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern IntPtr LoadLibraryEx(string path, IntPtr file, uint flags);
        [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool SetDllDirectory(string path);
        [DllImport("kernel32", CharSet = CharSet.Ansi, SetLastError = true)]
        static extern IntPtr GetProcAddress(IntPtr module, string name);
        const uint LOAD_WITH_ALTERED_SEARCH_PATH = 8;

        [StructLayout(LayoutKind.Sequential, Pack = 8)]
        struct CallbackMsg { public int User; public int Id; public IntPtr Param; public int ParamSize; }

        [UnmanagedFunctionPointer(CallingConvention.Cdecl, CharSet = CharSet.Ansi)]
        delegate IntPtr CreateInterfaceFn(string version, IntPtr returnCode);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        delegate bool GetCallbackFn(int pipe, out CallbackMsg msg);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        delegate void FreeCallbackFn(int pipe);

        [UnmanagedFunctionPointer(CallingConvention.ThisCall)]
        delegate int CreatePipeFn(IntPtr self);
        [UnmanagedFunctionPointer(CallingConvention.ThisCall)]
        [return: MarshalAs(UnmanagedType.I1)]
        delegate bool ReleasePipeFn(IntPtr self, int pipe);
        [UnmanagedFunctionPointer(CallingConvention.ThisCall)]
        delegate int ConnectUserFn(IntPtr self, int pipe);
        [UnmanagedFunctionPointer(CallingConvention.ThisCall)]
        delegate void ReleaseUserFn(IntPtr self, int pipe, int user);
        [UnmanagedFunctionPointer(CallingConvention.ThisCall, CharSet = CharSet.Ansi)]
        delegate IntPtr GetUserInterfaceFn(IntPtr self, int user, int pipe, string version);
        [UnmanagedFunctionPointer(CallingConvention.ThisCall, CharSet = CharSet.Ansi)]
        delegate IntPtr GetUtilsFn(IntPtr self, int pipe, string version);
        [UnmanagedFunctionPointer(CallingConvention.ThisCall)]
        [return: MarshalAs(UnmanagedType.I1)]
        delegate bool IsSubscribedAppFn(IntPtr self, uint appId);
        [UnmanagedFunctionPointer(CallingConvention.ThisCall)]
        delegate uint GetAppIdFn(IntPtr self);

        IntPtr client, apps, utils;
        int pipe, user;
        IsSubscribedAppFn isSubscribedApp;
        GetCallbackFn getCallback;
        FreeCallbackFn freeCallback;

        static T Method<T>(IntPtr obj, int slot) where T : class
        {
            IntPtr vtable = Marshal.ReadIntPtr(obj);
            IntPtr fn = Marshal.ReadIntPtr(vtable, slot * IntPtr.Size);
            return (T)(object)Marshal.GetDelegateForFunctionPointer(fn, typeof(T));
        }

        static T Export<T>(IntPtr module, string name) where T : class
        {
            IntPtr fn = GetProcAddress(module, name);
            if (fn == IntPtr.Zero) throw new Exception("steamclient64.dll 缺少 " + name);
            return (T)(object)Marshal.GetDelegateForFunctionPointer(fn, typeof(T));
        }

        public SteamConnection()
        {
            string dir = SteamEnv.InstallPath;
            if (dir == null) throw new Exception("找不到 Steam");
            string dll = Path.Combine(dir, "steamclient64.dll");
            SetDllDirectory(dir);
            IntPtr module = LoadLibraryEx(dll, IntPtr.Zero, LOAD_WITH_ALTERED_SEARCH_PATH);
            if (module == IntPtr.Zero) throw new Exception("無法載入 steamclient64.dll");

            CreateInterfaceFn createInterface = Export<CreateInterfaceFn>(module, "CreateInterface");
            getCallback = Export<GetCallbackFn>(module, "Steam_BGetCallback");
            freeCallback = Export<FreeCallbackFn>(module, "Steam_FreeLastCallback");

            client = createInterface("SteamClient018", IntPtr.Zero);
            if (client == IntPtr.Zero) throw new Exception("Steam 版本不支援");

            pipe = Method<CreatePipeFn>(client, 0)(client);
            if (pipe == 0) throw new Exception("連不上 Steam，請確認 Steam 已開啟");
            user = Method<ConnectUserFn>(client, 2)(client, pipe);
            if (user == 0) { Dispose(); throw new Exception("Steam 尚未登入"); }

            utils = Method<GetUtilsFn>(client, 9)(client, pipe, "SteamUtils009");
            apps = Method<GetUserInterfaceFn>(client, 15)(client, user, pipe, "STEAMAPPS_INTERFACE_VERSION008");
            if (utils == IntPtr.Zero || apps == IntPtr.Zero) { Dispose(); throw new Exception("Steam 介面不支援"); }
            isSubscribedApp = Method<IsSubscribedAppFn>(apps, 6);
        }

        public uint AppId { get { return Method<GetAppIdFn>(utils, 9)(utils); } }
        public bool Owns(uint appId) { return isSubscribedApp(apps, appId); }

        /// <summary>Discard queued events so they do not pile up during long sessions.</summary>
        public void DrainCallbacks()
        {
            CallbackMsg msg;
            while (getCallback(pipe, out msg)) freeCallback(pipe);
        }

        public void Dispose()
        {
            if (client == IntPtr.Zero || pipe == 0) return;
            if (user != 0) Method<ReleaseUserFn>(client, 4)(client, pipe, user);
            Method<ReleasePipeFn>(client, 1)(client, pipe);
            user = 0;
            pipe = 0;
        }
    }

    sealed class GameInfo
    {
        public uint AppId;
        public string Name;
        public string Type;
        public int PlaytimeMinutes = -1;   // -1: never played
        public bool Installed;
    }

    /// <summary>Reads game names and playtime from Steam's local files. Read-only.</summary>
    static class Library
    {
        const uint ShardMagic = 0x0756442A;
        const int HeaderSize = 44, EntrySize = 80, HashSize = 20;

        static byte[] ReadShared(string path)
        {
            using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (MemoryStream ms = new MemoryStream())
            {
                fs.CopyTo(ms);
                return ms.ToArray();
            }
        }

        /// <summary>Every app in Steam's local cache (owned or not).</summary>
        public static List<GameInfo> ReadAppInfo()
        {
            string dir = Path.Combine(SteamEnv.InstallPath, @"appcache\appinfo");
            if (!Directory.Exists(dir)) throw new Exception("找不到 Steam 的遊戲資料：" + dir);

            List<GameInfo> result = new List<GameInfo>();
            int bad = 0, files = 0;
            foreach (string file in Directory.GetFiles(dir, "appinfo_*.vdf"))
            {
                files++;
                try { ReadShard(ReadShared(file), result); }
                catch (Exception) { bad++; }   // e.g. Steam is rewriting this one right now
            }
            if (files == 0 || bad > files / 2) throw new Exception("Steam 的遊戲資料格式無法辨識，可能是 Steam 更新過。");
            return result;
        }

        static void ReadShard(byte[] b, List<GameInfo> result)
        {
            if (BitConverter.ToUInt32(b, 0) != ShardMagic) throw new InvalidDataException();
            int count = BitConverter.ToInt32(b, 16);
            int stringCount = BitConverter.ToInt32(b, 24);
            int stringBytes = BitConverter.ToInt32(b, 28);
            int stringsAt = HeaderSize + count * EntrySize;
            int dataAt = stringsAt + stringBytes;

            string[] keys = new string[stringCount];
            int pos = stringsAt;
            for (int i = 0; i < stringCount; i++) keys[i] = ReadString(b, ref pos);

            for (int i = 0; i < count; i++)
            {
                int entry = HeaderSize + i * EntrySize;
                uint appId = BitConverter.ToUInt32(b, entry);
                pos = dataAt + BitConverter.ToInt32(b, entry + 4) + HashSize;
                Dictionary<string, object> root = ReadNode(b, ref pos, keys);
                Dictionary<string, object> common = Child(Child(root, "appinfo"), "common");
                if (common == null) continue;

                GameInfo g = new GameInfo();
                g.AppId = appId;
                g.Type = Text(common, "type") ?? "";
                g.Name = Text(Child(common, "name_localized"), "tchinese") ?? Text(common, "name");
                if (g.Name != null) result.Add(g);
            }
        }

        static string ReadString(byte[] b, ref int pos)
        {
            int end = Array.IndexOf(b, (byte)0, pos);
            if (end < 0) throw new InvalidDataException();
            string s = Encoding.UTF8.GetString(b, pos, end - pos);
            pos = end + 1;
            return s;
        }

        static Dictionary<string, object> ReadNode(byte[] b, ref int pos, string[] keys)
        {
            Dictionary<string, object> node = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
            while (true)
            {
                byte type = b[pos++];
                if (type == 8) return node;
                string key = keys[BitConverter.ToInt32(b, pos)];
                pos += 4;
                switch (type)
                {
                    case 0: node[key] = ReadNode(b, ref pos, keys); break;
                    case 1: node[key] = ReadString(b, ref pos); break;
                    case 2: case 3: case 4: case 6: pos += 4; break;
                    case 7: case 10: pos += 8; break;
                    default: throw new InvalidDataException();
                }
            }
        }

        static Dictionary<string, object> Child(Dictionary<string, object> node, string key)
        {
            object v;
            return node != null && node.TryGetValue(key, out v) ? v as Dictionary<string, object> : null;
        }

        static string Text(Dictionary<string, object> node, string key)
        {
            object v;
            string s = node != null && node.TryGetValue(key, out v) ? v as string : null;
            return string.IsNullOrEmpty(s) ? null : s;
        }

        static Dictionary<string, object> ReadTextFile(string file)
        {
            int pos = 0;
            return ReadTextNode(Encoding.UTF8.GetString(ReadShared(file)).TrimStart('\uFEFF'), ref pos);
        }

        /// <summary>Games fully installed on this computer, across all Steam library folders.</summary>
        public static HashSet<uint> ReadInstalled()
        {
            HashSet<uint> result = new HashSet<uint>();
            string index = Path.Combine(SteamEnv.InstallPath, @"steamapps\libraryfolders.vdf");
            if (!File.Exists(index)) return result;
            Dictionary<string, object> folders = Child(ReadTextFile(index), "libraryfolders");
            if (folders == null) return result;

            foreach (string key in folders.Keys)
            {
                string path = Text(Child(folders, key), "path");
                if (path == null || !Directory.Exists(Path.Combine(path, "steamapps"))) continue;   // e.g. unplugged drive
                foreach (string file in Directory.GetFiles(Path.Combine(path, "steamapps"), "appmanifest_*.acf"))
                {
                    Dictionary<string, object> app = Child(ReadTextFile(file), "AppState");
                    uint id;
                    int state;
                    if (uint.TryParse(Text(app, "appid"), out id) && int.TryParse(Text(app, "StateFlags"), out state) && (state & 4) != 0)
                        result.Add(id);
                }
            }
            return result;
        }

        static string PlaytimeFile
        {
            get { return Path.Combine(SteamEnv.InstallPath, "userdata\\" + SteamEnv.ActiveAccountId + "\\config\\localconfig.vdf"); }
        }

        /// <summary>Changes whenever Steam rewrites its playtime record.</summary>
        public static DateTime PlaytimeStamp { get { return File.GetLastWriteTimeUtc(PlaytimeFile); } }

        /// <summary>appid -> total minutes, as last recorded by Steam. Games never played are absent.</summary>
        public static Dictionary<uint, int> ReadPlaytime()
        {
            Dictionary<uint, int> result = new Dictionary<uint, int>();
            if (!File.Exists(PlaytimeFile)) return result;

            Dictionary<string, object> node = ReadTextFile(PlaytimeFile);
            foreach (string key in new string[] { "UserLocalConfigStore", "Software", "Valve", "Steam", "apps" })
                node = Child(node, key);
            if (node == null) return result;

            foreach (string id in node.Keys)
            {
                uint appId;
                int minutes;
                Dictionary<string, object> app = Child(node, id);
                if (!uint.TryParse(id, out appId)) continue;
                if (int.TryParse(Text(app, "Playtime"), out minutes)) result[appId] = minutes;
                else if (Text(app, "LastPlayed") != null) result[appId] = 0;   // opened, but no minutes recorded
            }
            return result;
        }

        static Dictionary<string, object> ReadTextNode(string s, ref int pos)
        {
            Dictionary<string, object> node = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
            string key = null;
            while (pos < s.Length)
            {
                char c = s[pos++];
                if (c == '}') return node;
                if (c == '{') { node[key ?? ""] = ReadTextNode(s, ref pos); key = null; }
                else if (c == '"')
                {
                    StringBuilder sb = new StringBuilder();
                    while (pos < s.Length && s[pos] != '"')
                    {
                        if (s[pos] == '\\' && pos + 1 < s.Length) pos++;
                        sb.Append(s[pos++]);
                    }
                    pos++;
                    if (key == null) key = sb.ToString();
                    else { node[key] = sb.ToString(); key = null; }
                }
            }
            return node;
        }
    }
}
