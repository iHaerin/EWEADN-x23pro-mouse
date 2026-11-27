using System;

namespace X23Studio.Native
{
    public sealed partial class NativeSettingsStore
    {
        public NativeProfile CreateProfile(string name)
        {
            return DuplicateProfile(ActiveProfileId, name);
        }

        public NativeProfile DuplicateProfile(string id, string name)
        {
            lock (sync)
            {
                Snapshot next = Capture();
                if (next.Profiles.Count >= MaxProfiles) throw Invalid("最多保留 30 个配置。");
                NativeProfile source = next.Profiles.Find(delegate(NativeProfile p) { return p.Id == id; });
                if (source == null) throw Invalid("未找到该配置。");
                NativeProfile copy = source.Clone(); copy.Id = Guid.NewGuid().ToString("N"); copy.Name = ProfileName(name);
                next.Profiles.Add(copy); next.ActiveId = copy.Id; Validate(next); Commit(next); return ActiveProfile;
            }
        }

        public void RenameProfile(string id, string name)
        {
            lock (sync)
            {
                Snapshot next = Capture();
                NativeProfile profile = next.Profiles.Find(delegate(NativeProfile p) { return p.Id == id; });
                if (profile == null) throw Invalid("未找到该配置。");
                profile.Name = ProfileName(name); Validate(next); Commit(next);
            }
        }

        public void DeleteProfile(string id)
        {
            lock (sync)
            {
                Snapshot next = Capture();
                if (next.Profiles.Count <= 1) throw Invalid("至少保留一个配置。");
                int removed = next.Profiles.RemoveAll(delegate(NativeProfile p) { return p.Id == id; });
                if (removed == 0) throw Invalid("未找到该配置。");
                if (next.ActiveId == id) next.ActiveId = next.Profiles[0].Id;
                Validate(next); Commit(next);
            }
        }

        public void ResetProfileToDefaults(string id)
        {
            lock (sync)
            {
                Snapshot next = Capture();
                int index = next.Profiles.FindIndex(delegate(NativeProfile p) { return p.Id == id; });
                if (index < 0) throw Invalid("未找到该配置。");
                var defaults = new NativeSettingsStore(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "x23-unused-native.json"));
                NativeProfile replacement = defaults.ActiveProfile.Clone();
                replacement.Id = id; replacement.Name = next.Profiles[index].Name;
                next.Profiles[index] = replacement; Validate(next); Commit(next);
            }
        }

        private static string ProfileName(string value)
        {
            string name = value == null ? "" : value.Trim();
            if (name.Length < 1 || name.Length > 24) throw Invalid("配置名称须为 1 至 24 个字符。");
            return name;
        }
    }
}
