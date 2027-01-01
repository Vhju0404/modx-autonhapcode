using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using ModKit;

namespace Mod.GiftCode
{
    /// <summary>
    /// Cấu hình runtime của plugin Auto Nhập Code (đọc từ profileFile khi khởi chạy & hot-sync từ Go QLTK).
    /// </summary>
    public sealed class GiftCodeConfig
    {
        public string ServerId { get; set; } = "";
        public List<string> PendingCodes { get; } = new List<string>();
        public int DelayBetweenCodesMs { get; set; } = 1100;
        public int RetryPerCode { get; set; } = 2;
        public int CodeReplyTimeoutSec { get; set; } = 6;
        public bool AutoStopWhenDone { get; set; } = true;
        public double GameSpeed { get; set; } = 2.0;
        public int CharSpeed { get; set; } = 9;
        public string EcoMode { get; set; } = "maponly";
        public int FpsLimit { get; set; } = 20;
        public bool BlackScreen { get; set; }
        public bool PrivacyMode { get; set; }
        public bool DropItemEnabled { get; set; }
        public string DropItemIds { get; set; } = "";

        public bool LoadFromProfileFile(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return false;
            try
            {
                string raw = File.ReadAllText(path);
                using var doc = JsonDocument.Parse(raw);
                return ApplyJsonElement(doc.RootElement);
            }
            catch { return false; }
        }

        public bool ApplyJsonElement(JsonElement root)
        {
            if (root.ValueKind != JsonValueKind.Object) return false;

            if (root.TryGetProperty("server", out var sv) && sv.ValueKind == JsonValueKind.String)
                ServerId = sv.GetString() ?? "";

            if (root.TryGetProperty("pending_codes", out var codes) && codes.ValueKind == JsonValueKind.Array)
            {
                PendingCodes.Clear();
                foreach (var el in codes.EnumerateArray())
                {
                    if (el.ValueKind == JsonValueKind.String)
                    {
                        string c = (el.GetString() ?? "").Trim();
                        if (c.Length > 0) PendingCodes.Add(c);
                    }
                }
            }

            if (root.TryGetProperty("settings", out var st) && st.ValueKind == JsonValueKind.Object)
                ApplySettingsObject(st);
            else
                ApplySettingsObject(root);

            ApplyEngineTuning();
            return true;
        }

        private void ApplySettingsObject(JsonElement st)
        {
            if (TryGetInt(st, "delay_between_codes_ms", out int d)) DelayBetweenCodesMs = System.Math.Clamp(d, 300, 15000);
            if (TryGetInt(st, "retry_per_code", out int r)) RetryPerCode = System.Math.Clamp(r, 0, 5);
            if (TryGetInt(st, "code_reply_timeout_sec", out int t)) CodeReplyTimeoutSec = System.Math.Clamp(t, 2, 30);
            if (TryGetBool(st, "auto_stop_when_done", out bool asd)) AutoStopWhenDone = asd;
            if (TryGetDouble(st, "game_speed", out double gs)) GameSpeed = System.Math.Clamp(gs, 1.0, 4.0);
            if (TryGetInt(st, "char_speed", out int cs)) CharSpeed = System.Math.Clamp(cs, 4, 15);
            if (TryGetInt(st, "fps_limit", out int fps)) FpsLimit = System.Math.Clamp(fps, 8, 60);
            if (TryGetBool(st, "black_screen", out bool bs)) BlackScreen = bs;
            if (TryGetBool(st, "privacy_mode", out bool pm)) PrivacyMode = pm;
            if (TryGetBool(st, "drop_item_enabled", out bool die)) DropItemEnabled = die;
            if (st.TryGetProperty("drop_item_ids", out var dids) && dids.ValueKind == JsonValueKind.String)
                DropItemIds = (dids.GetString() ?? "").Trim();
            if (st.TryGetProperty("eco_mode", out var em) && em.ValueKind == JsonValueKind.String)
                EcoMode = (em.GetString() ?? "maponly").Trim().ToLowerInvariant();
        }

        public void ApplyEngineTuning()
        {
            ModConfig.GameSpeed = GameSpeed;
            ModConfig.TargetFps = FpsLimit;
            EcoRender.MaskCredentials = PrivacyMode;
            if (BlackScreen)
                EcoRender.Apply(ModKit.EcoMode.Blackout);
            else
                EcoRender.Apply(EcoRender.Parse(EcoMode, ModKit.EcoMode.MapOnly));
        }

        private static bool TryGetInt(JsonElement o, string name, out int val)
        {
            val = 0;
            return o.TryGetProperty(name, out var e) && e.ValueKind == JsonValueKind.Number && e.TryGetInt32(out val);
        }

        private static bool TryGetDouble(JsonElement o, string name, out double val)
        {
            val = 0;
            return o.TryGetProperty(name, out var e) && e.ValueKind == JsonValueKind.Number && e.TryGetDouble(out val);
        }

        private static bool TryGetBool(JsonElement o, string name, out bool val)
        {
            val = false;
            if (!o.TryGetProperty(name, out var e)) return false;
            if (e.ValueKind == JsonValueKind.True) { val = true; return true; }
            if (e.ValueKind == JsonValueKind.False) { val = false; return true; }
            return false;
        }
    }
}
