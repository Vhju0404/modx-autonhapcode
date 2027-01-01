using System;
using System.Collections.Generic;

namespace Mod.GiftCode
{
    /// <summary>
    /// Bộ lọc an toàn 1-1 với Mod PC v2.0.5 (`AutoSkhLootFilter`) và Rust `bot/drop.rs`:
    /// Khóa tuyệt đối SKH (15 set + opt.type 9/10 + $/"Set "/"kích hoạt"), đồ nâng cấp/khóa/HSD,
    /// đồ Thần (&gt;=555), đồ có chỉ số phụ/sao vượt ngưỡng, và 5 nhóm vật phẩm thiết yếu.
    /// </summary>
    public static class AutoDropFilter
    {
        public const int OptStarsMax = 107;
        public const int OptStarsFilled = 102;

        private static readonly HashSet<int> SkhOptionIds = new HashSet<int>
        {
            127, 128, 129, 130, 131, 132, 133, 134, 135,
            233, 237, 241, 245, 254, 268
        };

        public static Dictionary<int, int> ParseRules(string raw)
        {
            var rules = new Dictionary<int, int>();
            if (string.IsNullOrWhiteSpace(raw)) return rules;
            string[] tokens = raw.Split(new[] { ',', ';', ' ', '\t', '\r', '\n', '|' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < tokens.Length; i++)
            {
                string tok = tokens[i].Trim();
                if (tok.Length == 0) continue;
                string idPart = tok;
                int minStars = 0;
                int colon = tok.IndexOf(':');
                if (colon >= 0)
                {
                    idPart = tok.Substring(0, colon).Trim();
                    string starPart = tok.Substring(colon + 1).Trim();
                    if (starPart.Length > 0)
                    {
                        if (!int.TryParse(starPart, out int parsedStars)) continue;
                        minStars = System.Math.Clamp(parsedStars, 0, 8);
                    }
                }
                if (!int.TryParse(idPart, out int id) || id < 0 || id > 32767) continue;
                if (rules.TryGetValue(id, out int prev))
                {
                    if (minStars > prev) rules[id] = minStars;
                }
                else
                {
                    rules[id] = minStars;
                }
            }
            return rules;
        }

        public static bool IsProtectedEssential(Item item)
        {
            if (item == null || item.template == null) return false;
            int id = item.template.id;
            int t = item.template.type;
            return t == 6 || id == 193 || id == 194 || id == 454 || id == 457
                || id == 521 || id == 921 || id == 1523 || id == 1524 || id == 1884;
        }

        public static bool IsSkh(Item item)
        {
            if (item == null || item.itemOption == null) return false;
            for (int i = 0; i < item.itemOption.Length; i++)
            {
                ItemOption opt = item.itemOption[i];
                if (opt == null || opt.optionTemplate == null) continue;
                if (SkhOptionIds.Contains(opt.optionTemplate.id)) return true;
                if (opt.optionTemplate.type == 9 || opt.optionTemplate.type == 10) return true;
                string name = opt.optionTemplate.name;
                if (!string.IsNullOrEmpty(name))
                {
                    if (name[0] == '$') return true;
                    string low = name.ToLowerInvariant();
                    if (low.Contains("set ") || low.Contains("kích hoạt") || low.Contains("kich hoat"))
                        return true;
                }
            }
            return false;
        }

        public static int GetStars(Item item)
        {
            if (item == null || item.itemOption == null) return 0;
            int stars = 0;
            for (int i = 0; i < item.itemOption.Length; i++)
            {
                ItemOption opt = item.itemOption[i];
                if (opt == null || opt.optionTemplate == null) continue;
                int oid = opt.optionTemplate.id;
                if (oid == OptStarsMax || oid == OptStarsFilled)
                    if (opt.param > stars) stars = opt.param;
            }
            return stars;
        }

        public static bool HasLockedOrExpiryOrUpgrade(Item item)
        {
            if (item == null) return false;
            if (item.upgrade > 0 || item.isLock || item.isExpires) return true;
            if (item.itemOption == null) return false;
            for (int i = 0; i < item.itemOption.Length; i++)
            {
                ItemOption opt = item.itemOption[i];
                if (opt == null || opt.optionTemplate == null) continue;
                int id = opt.optionTemplate.id;
                if (id == 72 && opt.param > 0) return true;
                if (id == 30 || id == 34 || id == 35 || id == 36
                    || id == 63 || id == 64 || id == 93 || id == 252 || id == 264)
                    return true;
            }
            return false;
        }

        private static bool IsBaseStatForEquipType(int itemType, int optId)
        {
            switch (itemType)
            {
                case 0: return optId == 47;
                case 1: return optId == 6 || optId == 22;
                case 2: return optId == 0;
                case 3: return optId == 7 || optId == 23;
                case 4: return optId == 14;
                default: return false;
            }
        }

        private static bool IsHarmlessMetaOption(int optId)
            => optId == 21 || optId == 31 || optId == 73 || optId == 86 || optId == 87;

        public static bool IsPlainWhiteEquipment(Item item, bool allowStars)
        {
            if (item == null || item.template == null) return false;
            int t = item.template.type;
            if (t < 0 || t > 4) return false;
            if (IsSkh(item) || HasLockedOrExpiryOrUpgrade(item)) return false;
            if (item.itemOption == null) return true;
            for (int i = 0; i < item.itemOption.Length; i++)
            {
                ItemOption opt = item.itemOption[i];
                if (opt == null || opt.optionTemplate == null) continue;
                int id = opt.optionTemplate.id;
                if (IsBaseStatForEquipType(t, id) || IsHarmlessMetaOption(id)) continue;
                if (allowStars && (id == OptStarsMax || id == OptStarsFilled)) continue;
                return false;
            }
            return true;
        }

        public static bool CanSafeDropByRule(Item item, int minStarsToKeep)
        {
            if (item == null || item.template == null || item.template.type == 99) return false;
            if (IsProtectedEssential(item)) return false;
            int t = item.template.type;
            if (t < 0 || t > 4) return item.upgrade <= 0;
            if (item.template.id >= 555 || IsSkh(item) || HasLockedOrExpiryOrUpgrade(item)) return false;
            if (minStarsToKeep <= 0) return IsPlainWhiteEquipment(item, allowStars: false);
            if (!IsPlainWhiteEquipment(item, allowStars: true)) return false;
            return GetStars(item) < minStarsToKeep;
        }

        public static string BagKey(Item item, int slotIndex)
        {
            if (item == null || item.template == null) return "";
            uint h = 17u;
            if (item.itemOption != null)
            {
                for (int i = 0; i < item.itemOption.Length; i++)
                {
                    ItemOption o = item.itemOption[i];
                    if (o == null || o.optionTemplate == null) continue;
                    unchecked
                    {
                        h = h * 31u + (uint)o.optionTemplate.id;
                        h = h * 31u + (uint)o.param;
                    }
                }
            }
            return item.template.id + ":" + slotIndex + ":" + h.ToString("x");
        }
    }
}
