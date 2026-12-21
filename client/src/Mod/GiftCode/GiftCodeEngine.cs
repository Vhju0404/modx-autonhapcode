using System;
using System.Collections.Generic;
using Mod.Core;
using ModKit;

namespace Mod.GiftCode
{
    public enum GiftState
    {
        WaitWorld,
        Revive,
        NavigateDaoKame,
        MoveToSanta,
        OpenSantaMenu,
        WaitClientInput,
        WaitServerReply,
        CooldownNext,
        Done
    }

    /// <summary>
    /// Máy trạng thái HFSM tự Xmap ra Đảo Kamê (Map 5) -> Santa [39] -> Nhập mã quà tặng (cmd=-125) -> ghi nhận kết quả.
    /// </summary>
    public sealed class GiftCodeEngine
    {
        private const string LeaseName = "GiftCode";
        private const int MaxCaptchaRecoveryRetries = 3;
        public const long CaptchaSettleHoldMs = 450L;
        public const long CaptchaMaxStuckMs = 35000L;

        private readonly GiftCodeConfig _cfg;
        private readonly GiftCodeBridge _bridge;

        private readonly List<string> _queue = new List<string>();
        private readonly HashSet<string> _handled = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        private GiftState _state = GiftState.WaitWorld;
        private long _stateEnteredAt;
        private int _codeIndex;
        private int _codeAttempt;
        private int _menuRetry;

        private int _okCount;
        private int _usedCount;
        private int _failCount;
        private bool _bagFullStopped;
        private bool _doneEmitted;

        // Đồng bộ nhận hộp thoại cmd=-125 & phản hồi server
        private int _inputSeq;
        private int _seenInputSeq;
        private TField[] _pendingFields;
        private string _pendingInputTitle = "";

        private int _bagQtyBeforeSubmit;
        private int _bagUsedBeforeSubmit;
        private long _submittedAtMs;
        private long _cooldownUntilMs;
        private bool _gotReply;
        private string _replyStatus = "";
        private string _replyMessage = "";
        private string _lastRawMessage = "";
        private long _lastReviveSentAt;
        private long _captchaActiveSinceMs;
        private long _captchaClearHoldUntilMs;
        private bool _captchaInterruptedSanta;
        private int _captchaRecoveryRetries;

        public string FsmStateName => _state.ToString();
        public string StatusText { get; private set; } = "Đang chờ vào game...";
        public string CurrentCode => (_codeIndex >= 0 && _codeIndex < _queue.Count) ? _queue[_codeIndex] : "";
        public int DoneCount => _okCount + _usedCount + _failCount;
        public int TotalCount => _queue.Count;

        public GiftCodeEngine(GiftCodeConfig cfg, GiftCodeBridge bridge)
        {
            _cfg = cfg;
            _bridge = bridge;
            ReloadQueueFromConfig();
        }

        public void ResetHandledAndReload()
        {
            _handled.Clear();
            _okCount = 0;
            _usedCount = 0;
            _failCount = 0;
            _codeIndex = 0;
            _codeAttempt = 0;
            _captchaInterruptedSanta = false;
            _captchaRecoveryRetries = 0;
            _bagFullStopped = false;
            _doneEmitted = false;
            ReloadQueueFromConfig();
            if (_queue.Count > 0)
                Transition(GiftState.WaitWorld, Environment.TickCount64, $"Đã reset — chạy lại {_queue.Count} mã");
        }

        public void ReloadQueueFromConfig()
        {
            _queue.Clear();
            for (int i = 0; i < _cfg.PendingCodes.Count; i++)
            {
                string c = _cfg.PendingCodes[i];
                if (!string.IsNullOrWhiteSpace(c) && !_handled.Contains(c))
                    _queue.Add(c);
            }
            if (_queue.Count > 0 && _state == GiftState.Done)
            {
                _doneEmitted = false;
                _bagFullStopped = false;
                _codeIndex = 0;
                _codeAttempt = 0;
                Transition(GiftState.WaitWorld, Environment.TickCount64, $"Có {_queue.Count} mã mới");
            }
        }

        public void OnClientInput(string title, TField[] fields)
        {
            if (fields == null || fields.Length == 0) return;
            if (_state != GiftState.OpenSantaMenu && _state != GiftState.WaitClientInput) return;
            _pendingInputTitle = title ?? "";
            _pendingFields = fields;
            _inputSeq++;
        }

        public void OnServerMessage(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return;
            if (_state != GiftState.WaitServerReply || _gotReply) return;

            int bagDelta = ComputeBagDelta();
            string cls = GiftCodeRules.ClassifyServerReply(text, bagDelta);
            if (cls == GiftCodeRules.StatusIgnore)
            {
                if (!GiftCodeRules.IsBroadcastNoise(text) && string.IsNullOrEmpty(_lastRawMessage))
                    _lastRawMessage = text.Trim();
                return;
            }
            _gotReply = true;
            _replyStatus = cls;
            _replyMessage = text.Trim();
        }

        public void OnDisconnected()
        {
            ControlLease.Release(LeaseName);
            MapRouter.Instance.Cancel();
            if (_state != GiftState.Done)
                Transition(GiftState.WaitWorld, Environment.TickCount64, "Mất kết nối — chờ vào lại");
        }

        public static bool IsCaptchaStuck(long activeSinceMs, long nowMs)
            => activeSinceMs > 0 && nowMs - activeSinceMs >= CaptchaMaxStuckMs;

        public static bool ShouldKeepTicking(bool inGame, bool onClientInput) => inGame || onClientInput;

        /// <summary>
        /// Kiểm tra có phải tạm khóa FSM vì đang có Captcha hoặc đang chờ ổn định 450ms sau khi Captcha nổ hay không (khớp 1-1 Rust).
        /// </summary>
        public static bool ShouldPauseForCaptcha(bool hasCaptcha, long nowMs, ref long activeSinceMs, ref long clearHoldUntilMs)
        {
            if (hasCaptcha)
            {
                if (activeSinceMs == 0) activeSinceMs = nowMs;
                return true;
            }
            if (activeSinceMs > 0)
            {
                activeSinceMs = 0;
                clearHoldUntilMs = nowMs + CaptchaSettleHoldMs;
            }
            if (clearHoldUntilMs > 0 && nowMs < clearHoldUntilMs)
                return true;
            clearHoldUntilMs = 0;
            return false;
        }

        public void Tick(long nowMs)
        {
            if (ModConfig.Paused)
            {
                StatusText = "Đang tạm dừng";
                return;
            }

            if (_state == GiftState.Done)
            {
                EmitDoneIfNeeded();
                return;
            }

            if (_queue.Count == 0 || _codeIndex >= _queue.Count)
            {
                Transition(GiftState.Done, nowMs, "Đã xử lý xong toàn bộ mã");
                EmitDoneIfNeeded();
                return;
            }

            // Tự đóng popup chặn (thông báo khẩn / MsgDlg) khi KHÔNG chờ đọc ClientInput
            if (_state != GiftState.WaitClientInput)
                DismissBlockingPopups();

            bool onClientInput = GameCanvas.currentScreen is Assets.src.g.ClientInput
                && Session_ME.gI().isConnected()
                && GameOps.Me != null
                && !Char.isLoadingMap;

            if (!ShouldKeepTicking(GameOps.InGame, onClientInput))
            {
                if (_state != GiftState.WaitWorld)
                    Transition(GiftState.WaitWorld, nowMs, "Đang tải map / chờ vào game");
                return;
            }

            if (onClientInput && _state != GiftState.OpenSantaMenu && _state != GiftState.WaitClientInput)
            {
                if (GameScr.instance != null) GameScr.instance.switchToMe();
                Assets.src.g.ClientInput.gI().clearScreen();
            }

            if (GameOps.IsDead)
            {
                MapRouter.Instance.Cancel();
                if (_state != GiftState.Revive)
                    Transition(GiftState.Revive, nowMs, "Nhân vật chết — đang hồi sinh về nhà");
                TickRevive(nowMs);
                return;
            }

            // Khóa cứng FSM khi đang có Captcha + giữ ổn định 450ms sau khi nổ (1-1 với Rust & reg-up-vao-pt)
            bool hasCaptcha = (GameScr.instance != null && GameScr.instance.mobCapcha != null)
                || CaptchaSender.Instance.PendingCount > 0;
            if (hasCaptcha)
            {
                if ((_state == GiftState.OpenSantaMenu || _state == GiftState.WaitClientInput || _state == GiftState.WaitServerReply)
                    && !_gotReply && ComputeBagDelta() <= 0)
                {
                    _captchaInterruptedSanta = true;
                }
                if (_state == GiftState.WaitServerReply)
                    _submittedAtMs = nowMs;
            }
            if (ShouldPauseForCaptcha(hasCaptcha, nowMs, ref _captchaActiveSinceMs, ref _captchaClearHoldUntilMs))
            {
                if (hasCaptcha && IsCaptchaStuck(_captchaActiveSinceMs, nowMs))
                {
                    _captchaActiveSinceMs = 0;
                    _captchaClearHoldUntilMs = 0;
                    _captchaInterruptedSanta = false;
                    CaptchaSender.Instance.Clear();
                    ControlLease.Release(LeaseName);
                    StatusText = "Captcha kẹt quá 35s — tự kết nối lại...";
                    ModHost.HudStatus = StatusText;
                    SessionGuard.Instance.ForceRelog("captcha-stuck-35s");
                    return;
                }
                if (_state == GiftState.WaitServerReply)
                    _submittedAtMs = nowMs;
                StatusText = hasCaptcha ? "Đang giải Captcha — tạm khóa nhập mã..." : "Captcha đã giải — chờ ổn định...";
                ModHost.HudStatus = StatusText;
                return;
            }
            if (_captchaInterruptedSanta)
            {
                _captchaInterruptedSanta = false;
                if (_state == GiftState.WaitServerReply)
                {
                    if (!_gotReply && ComputeBagDelta() <= 0 && _captchaRecoveryRetries < MaxCaptchaRecoveryRetries)
                    {
                        _captchaRecoveryRetries++;
                        GameOps.CloseMenu();
                        Transition(GiftState.MoveToSanta, nowMs, $"Captcha đã giải — gửi lại mã [{CurrentCode}]");
                    }
                }
                else if (_state == GiftState.OpenSantaMenu || _state == GiftState.WaitClientInput)
                {
                    GameOps.CloseMenu();
                    Transition(GiftState.MoveToSanta, nowMs, "Captcha đã giải — mở lại Santa");
                }
            }

            // Áp dụng tốc độ chạy cấu hình khi không đứng ở ClientInput
            Char me = GameOps.Me;
            if (me != null && _cfg.CharSpeed >= 4 && _cfg.CharSpeed <= 15)
                me.cspeed = _cfg.CharSpeed;

            switch (_state)
            {
                case GiftState.WaitWorld:
                    TickWaitWorld(nowMs);
                    break;
                case GiftState.Revive:
                    Transition(GiftState.NavigateDaoKame, nowMs, "Đã hồi sinh — ra Đảo Kamê");
                    break;
                case GiftState.NavigateDaoKame:
                    TickNavigateDaoKame(nowMs);
                    break;
                case GiftState.MoveToSanta:
                    TickMoveToSanta(nowMs);
                    break;
                case GiftState.OpenSantaMenu:
                    TickOpenSantaMenu(nowMs);
                    break;
                case GiftState.WaitClientInput:
                    TickWaitClientInput(nowMs);
                    break;
                case GiftState.WaitServerReply:
                    TickWaitServerReply(nowMs);
                    break;
                case GiftState.CooldownNext:
                    if (nowMs >= _cooldownUntilMs)
                        Transition(GiftState.MoveToSanta, nowMs, $"Chuẩn bị nhập mã [{CurrentCode}]");
                    break;
            }
        }

        private void TickWaitWorld(long nowMs)
        {
            if (TileMap.mapID == GiftCodeRules.MapDaoKame)
                Transition(GiftState.MoveToSanta, nowMs, "Đã ở Đảo Kamê — tìm Santa");
            else
                Transition(GiftState.NavigateDaoKame, nowMs, $"Xmap Đảo Kamê (Map 5) từ Map {TileMap.mapID}");
        }

        private void TickRevive(long nowMs)
        {
            if (nowMs - _lastReviveSentAt >= 2000L && ActionGate.TryPass(ActionChannel.Npc, nowMs))
            {
                _lastReviveSentAt = nowMs;
                Service.gI().returnTownFromDead();
            }
        }

        private void TickNavigateDaoKame(long nowMs)
        {
            if (TileMap.mapID == GiftCodeRules.MapDaoKame)
            {
                MapRouter.Instance.Cancel();
                Transition(GiftState.MoveToSanta, nowMs, "Đã tới Đảo Kamê — tới gần Santa");
                return;
            }
            if (!MapRouter.Instance.IsBusy)
                MapRouter.Instance.GoTo(GiftCodeRules.MapDaoKame);
            StatusText = $"Xmap Đảo Kamê ({TileMap.mapName} -> Map 5)";
        }

        private void TickMoveToSanta(long nowMs)
        {
            if (TileMap.mapID != GiftCodeRules.MapDaoKame)
            {
                Transition(GiftState.NavigateDaoKame, nowMs, "Lệch map — Xmap lại Đảo Kamê");
                return;
            }
            if (!ControlLease.TryAcquire(LeaseName, LeaseTier.Task, 3000, nowMs))
                return;

            Npc santa = GameOps.FindNpc(GiftCodeRules.NpcSantaId) ?? GameOps.FindNpcByName("santa");
            if (santa == null)
            {
                if (nowMs - _stateEnteredAt > 6000L)
                    Transition(GiftState.NavigateDaoKame, nowMs, "Không thấy Santa — đồng bộ lại map");
                return;
            }
            Char me = GameOps.Me;
            int dist = System.Math.Abs(me.cx - santa.cx) + System.Math.Abs(me.cy - santa.cy);
            if (dist > 55)
            {
                GameOps.TeleportTo(santa.cx, santa.cy, snapFloor: true);
                StatusText = $"Đang tới Santa ({dist}px)";
                return;
            }
            GameOps.CloseMenu();
            _menuRetry = 0;
            _seenInputSeq = _inputSeq;
            if (GameOps.ApproachAndOpenNpc(santa))
                Transition(GiftState.OpenSantaMenu, nowMs, $"Mở menu Santa cho mã [{CurrentCode}]");
        }

        private void TickOpenSantaMenu(long nowMs)
        {
            if (_inputSeq != _seenInputSeq && _pendingFields != null)
            {
                SubmitActiveCode(nowMs);
                return;
            }
            Menu menu = GameCanvas.menu;
            if (menu != null && menu.showMenu && menu.menuItems != null && menu.menuItems.size() > 0)
            {
                var labels = new List<string>(menu.menuItems.size());
                for (int i = 0; i < menu.menuItems.size(); i++)
                    labels.Add(GameOps.GetCommandText(menu.menuItems.elementAt(i) as Command));

                int idx = GiftCodeRules.FindGiftMenuIndex(labels);
                if (idx < 0 && labels.Count >= 3)
                    idx = 2; // fallback index đã xác minh live trên Santa [39]
                if (idx >= 0)
                {
                    _seenInputSeq = _inputSeq;
                    if (GameOps.SelectMenuIndex(idx))
                        Transition(GiftState.WaitClientInput, nowMs, $"Đã chọn Nhập mã quà tặng -> chờ hộp thoại");
                    return;
                }
                GameOps.CloseMenu();
                FinishCurrentCode(GiftCodeRules.StatusError, "Không tìm thấy mục Nhập mã quà tặng ở Santa", 0, nowMs);
                return;
            }

            if (nowMs - _stateEnteredAt > 3500L)
            {
                _menuRetry++;
                if (_menuRetry >= 3)
                {
                    Transition(GiftState.MoveToSanta, nowMs, "Mở menu Santa quá hạn — thử lại");
                }
                else
                {
                    Npc santa = GameOps.FindNpc(GiftCodeRules.NpcSantaId);
                    if (santa != null && GameOps.ApproachAndOpenNpc(santa))
                        _stateEnteredAt = nowMs;
                }
            }
        }

        private void TickWaitClientInput(long nowMs)
        {
            if (_inputSeq != _seenInputSeq && _pendingFields != null)
            {
                SubmitActiveCode(nowMs);
                return;
            }
            // Fallback nếu ClientInput đang là currentScreen
            if (GameCanvas.currentScreen is Assets.src.g.ClientInput ci && ci.tf != null && ci.tf.Length > 0)
            {
                _pendingFields = ci.tf;
                SubmitActiveCode(nowMs);
                return;
            }
            if (nowMs - _stateEnteredAt > 4000L)
                Transition(GiftState.MoveToSanta, nowMs, "Chưa thấy khung nhập mã — mở lại Santa");
        }

        private void SubmitActiveCode(long nowMs)
        {
            string code = CurrentCode;
            TField[] fields = _pendingFields;
            _pendingFields = null;
            _seenInputSeq = _inputSeq;

            if (string.IsNullOrEmpty(code) || fields == null || fields.Length == 0)
            {
                Transition(GiftState.MoveToSanta, nowMs, "Thiếu trường nhập — thử lại");
                return;
            }

            _bagQtyBeforeSubmit = CountTotalBagQty();
            _bagUsedBeforeSubmit = CountUsedBagSlots();
            _gotReply = false;
            _replyStatus = "";
            _replyMessage = "";
            _lastRawMessage = "";
            _submittedAtMs = nowMs;

            fields[0].setText(code);
            Service.gI().sendClientInput(fields);
            if (GameScr.instance != null) GameScr.instance.switchToMe();
            Assets.src.g.ClientInput.gI().clearScreen();

            Transition(GiftState.WaitServerReply, nowMs, $"Đã gửi mã [{code}] — chờ server phản hồi...");
        }

        private void TickWaitServerReply(long nowMs)
        {
            int bagDelta = ComputeBagDelta();
            if (_gotReply)
            {
                if (_replyStatus == GiftCodeRules.StatusRetry)
                {
                    _codeAttempt++;
                    if (_codeAttempt <= _cfg.RetryPerCode)
                    {
                        long waitMs = 3500L + _codeAttempt * 1500L;
                        _cooldownUntilMs = nowMs + waitMs;
                        Transition(GiftState.CooldownNext, nowMs, $"Server quá tải [{CurrentCode}] — nghỉ {waitMs / 1000}s thử lại ({_codeAttempt}/{_cfg.RetryPerCode})");
                        return;
                    }
                    FinishCurrentCode(GiftCodeRules.StatusError, _replyMessage, bagDelta, nowMs);
                    return;
                }
                FinishCurrentCode(_replyStatus, _replyMessage, bagDelta, nowMs);
                return;
            }
            if (bagDelta > 0 && nowMs - _submittedAtMs >= 900L)
            {
                string msg = string.IsNullOrEmpty(_lastRawMessage) ? $"Nhận quà thành công (+{bagDelta} vật phẩm)" : _lastRawMessage;
                FinishCurrentCode(GiftCodeRules.StatusOK, msg, bagDelta, nowMs);
                return;
            }

            long timeoutMs = System.Math.Max(2000L, _cfg.CodeReplyTimeoutSec * 1000L);
            if (nowMs - _submittedAtMs >= timeoutMs)
            {
                if (!string.IsNullOrEmpty(_lastRawMessage))
                {
                    FinishCurrentCode(GiftCodeRules.StatusError, _lastRawMessage, bagDelta, nowMs);
                    return;
                }
                _codeAttempt++;
                if (_codeAttempt <= _cfg.RetryPerCode)
                {
                    Transition(GiftState.MoveToSanta, nowMs, $"Quá hạn phản hồi [{CurrentCode}] — thử lại ({_codeAttempt}/{_cfg.RetryPerCode})");
                }
                else
                {
                    FinishCurrentCode(GiftCodeRules.StatusError, "Hết thời gian chờ phản hồi server", 0, nowMs);
                }
            }
        }

        private void FinishCurrentCode(string status, string message, int bagDelta, long nowMs)
        {
            string code = CurrentCode;
            _handled.Add(code);
            _bridge.SendCodeResult(code, status, message, bagDelta);

            switch (status)
            {
                case GiftCodeRules.StatusOK: _okCount++; break;
                case GiftCodeRules.StatusUsed: _usedCount++; break;
                default: _failCount++; break;
            }

            DismissBlockingPopups();
            _codeAttempt = 0;
            _captchaInterruptedSanta = false;
            _captchaRecoveryRetries = 0;

            if (status == GiftCodeRules.StatusBagFull)
            {
                _bagFullStopped = true;
                Transition(GiftState.Done, nowMs, "Hành trang đầy — dừng nhập các mã kế");
                EmitDoneIfNeeded();
                return;
            }

            _codeIndex++;
            if (_codeIndex >= _queue.Count)
            {
                Transition(GiftState.Done, nowMs, $"Hoàn tất {_queue.Count} mã ({_okCount} OK · {_usedCount} đã dùng · {_failCount} lỗi)");
                EmitDoneIfNeeded();
                return;
            }

            _cooldownUntilMs = nowMs + System.Math.Max(300L, _cfg.DelayBetweenCodesMs);
            Transition(GiftState.CooldownNext, nowMs, $"Xong [{code}] ({status}) — chờ mã kế...");
        }

        private void EmitDoneIfNeeded()
        {
            if (_doneEmitted) return;
            _doneEmitted = true;
            ControlLease.Release(LeaseName);
            _bridge.SendAccountDone(_okCount, _usedCount, _failCount, _bagFullStopped, StatusText);
        }

        private void Transition(GiftState next, long nowMs, string status)
        {
            _state = next;
            _stateEnteredAt = nowMs;
            StatusText = status;
            ModHost.HudStatus = status;
        }

        private int ComputeBagDelta()
        {
            int qtyDelta = CountTotalBagQty() - _bagQtyBeforeSubmit;
            int slotDelta = CountUsedBagSlots() - _bagUsedBeforeSubmit;
            return System.Math.Max(qtyDelta, slotDelta);
        }

        private static int CountTotalBagQty()
        {
            Item[] bag = GameOps.Me?.arrItemBag;
            if (bag == null) return 0;
            int total = 0;
            for (int i = 0; i < bag.Length; i++)
                if (bag[i] != null) total += System.Math.Max(1, bag[i].quantity);
            return total;
        }

        private static int CountUsedBagSlots()
        {
            Item[] bag = GameOps.Me?.arrItemBag;
            if (bag == null) return 0;
            int used = 0;
            for (int i = 0; i < bag.Length; i++)
                if (bag[i] != null) used++;
            return used;
        }

        private static void DismissBlockingPopups()
        {
            try
            {
                if (ChatPopup.serverChatPopUp != null)
                {
                    ChatPopup.serverChatPopUp.perform(1001, null);
                    ChatPopup.serverChatPopUp = null;
                }
                if (ChatPopup.currChatPopup != null)
                {
                    if (ChatPopup.currChatPopup.cmdNextLine != null)
                        ChatPopup.currChatPopup.cmdNextLine.performAction();
                    else
                        ChatPopup.currChatPopup = null;
                }
                if (GameCanvas.currentDialog is MsgDlg md && md.left == null && md.right == null && md.center != null)
                {
                    GameCanvas.endDlg();
                }
            }
            catch { }
        }
    }
}
