using System;
using System.Text.Json;
using Mod.Core;
using ModKit;

namespace Mod.GiftCode
{
    /// <summary>
    /// Plugin chính kết nối GiftCodeBridge, GiftCodeConfig, GiftCodeEngine với ModHost & Game/.
    /// </summary>
    public sealed class GiftCodePlugin : ModPluginBase
    {
        public static readonly GiftCodePlugin Instance = new GiftCodePlugin();

        private GiftCodeConfig _cfg;
        private GiftCodeBridge _bridge;
        private GiftCodeEngine _engine;
        private int _captchaSeq;
        private byte[] _lastCaptchaPng;
        private string _lastCaptchaHint = "";
        private long _captchaSentAtMs;
        private int _captchaRetries;
        private bool _aiCaptchaAnswered;
        private const int MaxCaptchaRetries = 3;
        private const long CaptchaRetryIntervalMs = 7000L;

        public override string Name => "GiftCodePlugin";

        public override void OnInit(Win32Host host)
        {
            _cfg = new GiftCodeConfig();
            string profilePath = ModConfig.GetExtra("profileFile", "");
            _cfg.LoadFromProfileFile(profilePath);
            if (string.IsNullOrEmpty(_cfg.ServerId))
                _cfg.ServerId = ModConfig.GetExtra("server", "");

            _bridge = new GiftCodeBridge();
            _engine = new GiftCodeEngine(_cfg, _bridge);
            _bridge.Start();
        }

        public override void OnTick(int frameTick, long nowMs)
        {
            if (_bridge == null || _engine == null) return;

            _bridge.DrainCommands(HandleIpcCommand);
            TickCaptchaRetry(nowMs);
            _engine.Tick(nowMs);
            _bridge.MaybeSendTelemetry(
                nowMs,
                _engine.FsmStateName,
                _engine.StatusText,
                _engine.CurrentCode,
                _engine.DoneCount,
                _engine.TotalCount
            );
        }

        private void HandleIpcCommand(string cmd, JsonElement data)
        {
            switch (cmd)
            {
                case "config_sync":
                    if (_cfg.ApplyJsonElement(data))
                        _engine.ReloadQueueFromConfig();
                    break;
                case "reset_codes":
                    _engine.ResetHandledAndReload();
                    break;
                case "pause":
                    ModHost.SetPaused(true);
                    break;
                case "resume":
                    ModHost.SetPaused(false);
                    break;
                case "captcha_answer":
                    if (data.ValueKind == JsonValueKind.Object
                        && data.TryGetProperty("answer", out var ansEl)
                        && ansEl.ValueKind == JsonValueKind.String)
                    {
                        string ans = ansEl.GetString() ?? "";
                        if (!string.IsNullOrWhiteSpace(ans))
                        {
                            _aiCaptchaAnswered = true;
                            ModHost.SubmitCaptchaAnswer(ans);
                        }
                    }
                    break;
                case "exit":
                    _bridge.Stop();
                    Environment.Exit(0);
                    break;
            }
        }

        public override void OnClientInput(string title, TField[] fields)
        {
            _engine?.OnClientInput(title, fields);
        }

        public override void OnServerInfo(string text)
        {
            _engine?.OnServerMessage(text);
        }

        public override void OnChatPopup(string text)
        {
            _engine?.OnServerMessage(text);
        }

        public override bool OnItemRequest(sbyte itemAction, string info, sbyte where, sbyte index)
        {
            return _engine != null && _engine.OnItemRequest(itemAction, where, index);
        }

        public override void OnDialog(string text)
        {
            _engine?.OnServerMessage(text);
            if (string.IsNullOrEmpty(text)) return;
            if (GiftCodeRules.IsFatalAuthDialog(text))
            {
                _bridge?.SendEvent("fatal_error", text);
            }
            else if (!GameOps.IsInWorldSession)
            {
                _bridge?.SendEvent("login_status", text);
            }
        }

        private void TickCaptchaRetry(long nowMs)
        {
            if (_lastCaptchaPng == null || _lastCaptchaPng.Length == 0) return;
            bool active = GameScr.instance != null && GameScr.instance.mobCapcha != null;
            if (!active)
            {
                ClearCaptchaCache();
                return;
            }
            if (CaptchaSender.Instance.PendingCount > 0) return;
            if (_captchaRetries >= MaxCaptchaRetries) return;
            if (_captchaSentAtMs > 0 && nowMs - _captchaSentAtMs < CaptchaRetryIntervalMs) return;

            _captchaRetries++;
            _captchaSentAtMs = nowMs;
            _bridge?.SendCaptcha($"cap_{_captchaSeq}_{_captchaRetries}", _lastCaptchaPng, _lastCaptchaHint);
        }

        private void ClearCaptchaCache()
        {
            _lastCaptchaPng = null;
            _lastCaptchaHint = "";
            _captchaSentAtMs = 0;
            _captchaRetries = 0;
            _aiCaptchaAnswered = false;
        }

        public override void OnCaptchaImage(byte[] pngBytes, string challenge)
        {
            _captchaSeq++;
            _lastCaptchaPng = pngBytes;
            _lastCaptchaHint = challenge ?? "";
            _captchaRetries = 0;
            _aiCaptchaAnswered = false;
            _captchaSentAtMs = Environment.TickCount64;
            _bridge?.SendCaptcha($"cap_{_captchaSeq}_0", pngBytes, _lastCaptchaHint);
        }

        public override void OnCaptchaExploded()
        {
            if (_aiCaptchaAnswered)
                _bridge?.SendEvent("captcha_result", "ok");
            ClearCaptchaCache();
        }

        public override void OnDisconnected(bool isMainSession)
        {
            if (isMainSession)
            {
                ClearCaptchaCache();
                _engine?.OnDisconnected();
            }
        }

        public override void OnShutdown()
        {
            _bridge?.Stop();
        }
    }
}
