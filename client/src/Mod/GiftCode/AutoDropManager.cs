using System;
using System.Collections.Generic;
using ModKit;

namespace Mod.GiftCode
{
    /// <summary>
    /// Quản lý vứt đồ theo ID 2 bước (cmd=-43) chuẩn Mod PC v2.0.5 &amp; Rust `AutoDropManager`:
    /// - Bước 1: Service.gI().useItem(1, 1, slot, -1)
    /// - Chặn im lặng popup xác nhận cmd=-43 qua TryHandleDropConfirm (trả true)
    /// - Chờ adaptive confirm hold (420/1100/2200ms) -> xác minh lại BagKey -> gửi useItem(3 hoặc 2, 1, slot, -1)
    /// - Adaptive drop gap (1800/2600/3800/5200ms), backoff "Từ từ"/"Quá nhanh", blacklist ô kẹt TTL + con trỏ vòng tròn.
    /// </summary>
    public sealed class AutoDropManager
    {
        private const long DropConfirmTimeoutMs = 5000L;
        private const long RateLimitBackoffMs = 2600L;
        private const long BlacklistRejectTtlMs = 300000L;
        private const long BlacklistSameItemTtlMs = 60000L;
        private const long BlacklistTimeoutTtlMs = 12000L;

        private bool _enabled;
        private string _rawIds = "";
        private Dictionary<int, int> _rules = new Dictionary<int, int>();

        private bool _waitingConfirm;
        private int _pendingSlot = -1;
        private string _pendingKey = "";
        private int _pendingTplId = -1;
        private int _pendingQtyBefore;
        private long _pendingSentMs;

        private bool _hasConfirm;
        private sbyte _confirmItemAction;
        private sbyte _confirmSlot;
        private long _confirmSendAtMs;

        private long _lastDropActionMs;
        private long _rateLimitUntilMs;
        private int _rateLimitStrikes;
        private int _scanCursor;

        private readonly Dictionary<string, long> _blacklistUntil = new Dictionary<string, long>(StringComparer.Ordinal);
        private readonly Dictionary<string, int> _timeoutCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        private string _lastDropKey = "";
        private int _lastDropSlot = -1;
        private int _lastDropQty;
        private int _lastDropSameCount;
        private long _lastDropSentMs;

        public bool IsActive => _enabled && _rules.Count > 0;
        public bool IsWaitingConfirm => _waitingConfirm;

        public void ApplyConfig(bool enabled, string ids)
        {
            string trimmed = (ids ?? "").Trim();
            if (_enabled == enabled && _rawIds == trimmed) return;
            _enabled = enabled;
            _rawIds = trimmed;
            _rules = enabled ? AutoDropFilter.ParseRules(trimmed) : new Dictionary<int, int>();
            if (!IsActive) ResetPending();
        }

        public void ResetPending()
        {
            _waitingConfirm = false;
            _pendingSlot = -1;
            _pendingKey = "";
            _pendingTplId = -1;
            _pendingQtyBefore = 0;
            _pendingSentMs = 0;
            _hasConfirm = false;
            _confirmItemAction = 0;
            _confirmSlot = -1;
            _confirmSendAtMs = 0;
        }

        public void OnServerInfo(string raw, long nowMs)
        {
            if (string.IsNullOrWhiteSpace(raw)) return;
            string compact = GiftCodeRules.FoldCompact(raw);
            if (compact.Contains("khongthebo", StringComparison.Ordinal) || compact.Contains("khongthevut", StringComparison.Ordinal))
            {
                if (!string.IsNullOrEmpty(_lastDropKey) && nowMs - _lastDropSentMs <= 4500L)
                    _blacklistUntil[_lastDropKey] = nowMs + BlacklistRejectTtlMs;
                ResetPending();
            }
            if (compact.Contains("tutu", StringComparison.Ordinal) || compact.Contains("quanhanh", StringComparison.Ordinal))
            {
                _rateLimitStrikes = System.Math.Min(4, _rateLimitStrikes + 1);
                if (nowMs + RateLimitBackoffMs > _rateLimitUntilMs)
                    _rateLimitUntilMs = nowMs + RateLimitBackoffMs;
                ResetPending();
            }
        }

        public bool TryHandleDropConfirm(sbyte itemAction, sbyte where, sbyte index, long nowMs)
        {
            if (!IsActive || !_waitingConfirm) return false;
            if (where != 1 || (itemAction != 0 && itemAction != 1)) return false;
            if (_pendingSlot < 0 || index != _pendingSlot) return false;
            _hasConfirm = true;
            _confirmItemAction = itemAction;
            _confirmSlot = index;
            _confirmSendAtMs = nowMs + CurrentConfirmHoldMs();
            return true;
        }

        public bool HasDroppableItem(Item[] bag, long nowMs)
        {
            if (!IsActive || bag == null) return false;
            for (int i = 0; i < bag.Length; i++)
            {
                Item it = bag[i];
                if (it == null || it.template == null) continue;
                if (!_rules.TryGetValue(it.template.id, out int minStars)) continue;
                if (!AutoDropFilter.CanSafeDropByRule(it, minStars)) continue;
                string key = AutoDropFilter.BagKey(it, i);
                if (!IsBlacklisted(key, nowMs)) return true;
            }
            return false;
        }

        public string Tick(Item[] bag, long nowMs, Action<sbyte, sbyte, sbyte, sbyte> sendUseItem)
        {
            if (!IsActive || bag == null || bag.Length == 0 || sendUseItem == null) return null;

            if (_hasConfirm)
            {
                if (nowMs < _confirmSendAtMs || nowMs < _rateLimitUntilMs) return null;
                int slotIdx = _confirmSlot;
                sbyte act = _confirmItemAction;
                string expectedKey = _pendingKey;
                int expectedTpl = _pendingTplId;
                _hasConfirm = false;
                _confirmSendAtMs = 0;

                Item cur = (slotIdx >= 0 && slotIdx < bag.Length) ? bag[slotIdx] : null;
                if (cur == null || cur.template == null || cur.template.id != expectedTpl
                    || AutoDropFilter.BagKey(cur, slotIdx) != expectedKey)
                {
                    ResetPending();
                    return null;
                }

                sbyte confirmType = (sbyte)(act == 0 ? 3 : 2);
                sendUseItem(confirmType, 1, (sbyte)slotIdx, -1);
                _lastDropActionMs = nowMs;
                _lastDropSentMs = nowMs;
                RecordDropAttempt(cur, slotIdx, nowMs);
                _timeoutCounts.Remove(expectedKey);
                if (_rateLimitStrikes > 0) _rateLimitStrikes--;

                string name = cur.template.name ?? "";
                string label = string.IsNullOrEmpty(name) ? $"ID {expectedTpl}" : $"{name} [ID {expectedTpl}]";
                ResetPending();
                return $"Đã vứt {label} (ô {slotIdx})";
            }

            if (_waitingConfirm)
            {
                Item cur = (_pendingSlot >= 0 && _pendingSlot < bag.Length) ? bag[_pendingSlot] : null;
                bool stillSame = cur != null
                    && AutoDropFilter.BagKey(cur, _pendingSlot) == _pendingKey
                    && cur.quantity >= _pendingQtyBefore;
                if (!stillSame)
                {
                    _timeoutCounts.Remove(_pendingKey);
                    ResetPending();
                    return null;
                }
                if (nowMs - _pendingSentMs >= DropConfirmTimeoutMs)
                {
                    int fails = _timeoutCounts.TryGetValue(_pendingKey, out int prev) ? prev + 1 : 1;
                    if (fails >= 4)
                    {
                        _blacklistUntil[_pendingKey] = nowMs + BlacklistTimeoutTtlMs;
                        _timeoutCounts.Remove(_pendingKey);
                    }
                    else
                    {
                        _timeoutCounts[_pendingKey] = fails;
                    }
                    ResetPending();
                }
                return null;
            }

            if (nowMs < _rateLimitUntilMs || nowMs - _lastDropActionMs < CurrentDropGapMs())
                return null;

            PruneStale(bag, nowMs);
            int len = bag.Length;
            int start = _scanCursor % len;
            int chosenSlot = -1;
            Item chosenItem = null;
            string chosenKey = "";

            for (int step = 0; step < len; step++)
            {
                int i = (start + step) % len;
                Item it = bag[i];
                if (it == null || it.template == null) continue;
                if (!_rules.TryGetValue(it.template.id, out int minStars)) continue;
                if (!AutoDropFilter.CanSafeDropByRule(it, minStars)) continue;
                string key = AutoDropFilter.BagKey(it, i);
                if (IsBlacklisted(key, nowMs)) continue;
                chosenSlot = i;
                chosenItem = it;
                chosenKey = key;
                break;
            }

            if (chosenSlot < 0 || chosenItem == null) return null;

            _scanCursor = (chosenSlot + 1) % len;
            _waitingConfirm = true;
            _pendingSlot = chosenSlot;
            _pendingKey = chosenKey;
            _pendingTplId = chosenItem.template.id;
            _pendingQtyBefore = chosenItem.quantity;
            _pendingSentMs = nowMs;
            _lastDropActionMs = nowMs;
            _lastDropKey = chosenKey;
            _lastDropSentMs = nowMs;

            sendUseItem(1, 1, (sbyte)chosenSlot, -1);
            return null;
        }

        private long CurrentDropGapMs()
            => _rateLimitStrikes == 0 ? 1800L : _rateLimitStrikes == 1 ? 2600L : _rateLimitStrikes == 2 ? 3800L : 5200L;

        private long CurrentConfirmHoldMs()
            => _rateLimitStrikes == 0 ? 420L : _rateLimitStrikes == 1 ? 1100L : 2200L;

        private bool IsBlacklisted(string key, long nowMs)
        {
            if (string.IsNullOrEmpty(key) || !_blacklistUntil.TryGetValue(key, out long until)) return false;
            if (nowMs < until) return true;
            _blacklistUntil.Remove(key);
            return false;
        }

        private void PruneStale(Item[] bag, long nowMs)
        {
            if (_timeoutCounts.Count == 0 && _blacklistUntil.Count == 0) return;
            var alive = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < bag.Length; i++)
                if (bag[i] != null && bag[i].template != null) alive.Add(AutoDropFilter.BagKey(bag[i], i));

            if (_timeoutCounts.Count > 0)
            {
                var rm = new List<string>();
                foreach (var kv in _timeoutCounts) if (!alive.Contains(kv.Key)) rm.Add(kv.Key);
                for (int i = 0; i < rm.Count; i++) _timeoutCounts.Remove(rm[i]);
            }
            if (_blacklistUntil.Count > 0)
            {
                var rm = new List<string>();
                foreach (var kv in _blacklistUntil) if (!alive.Contains(kv.Key) || nowMs >= kv.Value) rm.Add(kv.Key);
                for (int i = 0; i < rm.Count; i++) _blacklistUntil.Remove(rm[i]);
            }
        }

        private void RecordDropAttempt(Item item, int slotIdx, long nowMs)
        {
            string key = AutoDropFilter.BagKey(item, slotIdx);
            if (_lastDropSlot == slotIdx && _lastDropKey == key && nowMs - _lastDropSentMs <= 15000L)
            {
                if (item.quantity == _lastDropQty)
                {
                    _lastDropSameCount++;
                    if (_lastDropSameCount >= 4)
                    {
                        _blacklistUntil[key] = nowMs + BlacklistSameItemTtlMs;
                        _lastDropSameCount = 0;
                    }
                }
                else
                {
                    _lastDropQty = item.quantity;
                    _lastDropSameCount = 1;
                }
            }
            else
            {
                _lastDropSlot = slotIdx;
                _lastDropQty = item.quantity;
                _lastDropSameCount = 1;
            }
            _lastDropKey = key;
        }
    }
}
