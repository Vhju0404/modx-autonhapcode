package model

import "time"

const (
	DefaultSocketPort = 20338
	DefaultWebPort    = 20339

	MapDaoKame = 5
	NpcSantaID = 39

	CodeStatusPending = "pending"
	CodeStatusOK      = "ok"
	CodeStatusUsed    = "used"
	CodeStatusInvalid = "invalid"
	CodeStatusBagFull = "bag_full"
	CodeStatusSkipped = "skipped"
	CodeStatusError   = "error"
)

// GiftCodeRule mô tả 1 mã quà tặng cấu hình trên QLTK (toàn server hoặc lọc theo danh sách server).
type GiftCodeRule struct {
	Code    string   `json:"code"`
	Servers []string `json:"servers,omitempty"` // rỗng = áp dụng mọi server; vd ["super3","sv2","sv15"]
	Enabled bool     `json:"enabled"`
	Note    string   `json:"note,omitempty"`
}

// CodeAttemptResult lưu kết quả nhập 1 mã cụ thể trên 1 tài khoản (lưu bền xuống disk).
type CodeAttemptResult struct {
	Code      string `json:"code"`
	Status    string `json:"status"` // ok | used | invalid | bag_full | skipped | error
	Message   string `json:"message,omitempty"`
	BagDelta  int    `json:"bag_delta,omitempty"`
	UpdatedAt int64  `json:"updated_at"`
}

// ServerConfig lưu thông tin cụm máy chủ NRO chính hoặc server tùy chỉnh (IP:Port).
type ServerConfig struct {
	ID   string `json:"id"`
	Name string `json:"name"`
	Host string `json:"host"`
	Port int    `json:"port"`
}

// Account lưu cấu hình + kết quả nhập code của 1 tài khoản.
// Mật khẩu chỉ tồn tại trên RAM/UI ở Password; trên đĩa chỉ lưu PasswordEnc (AES-256-GCM).
type Account struct {
	ID          string `json:"id"`
	Tag         string `json:"tag,omitempty"`
	Username    string `json:"username"`
	Password    string `json:"password,omitempty"`
	PasswordEnc string `json:"password_enc,omitempty"`
	Server      string `json:"server"` // "sv1".."sv15" | "super1".."super3" | custom
	ProxyID     string `json:"proxy_id,omitempty"`
	CustomProxy string `json:"custom_proxy,omitempty"`
	Enabled     bool   `json:"enabled"`
	Note        string `json:"note,omitempty"`
	CreatedAt   int64  `json:"created_at"`

	// Kết quả nhập code đồng bộ live & lưu bền
	CharID         int                          `json:"char_id"`
	CharName       string                       `json:"char_name"`
	BagFree        int                          `json:"bag_free"`
	CodeResults    map[string]CodeAttemptResult `json:"code_results,omitempty"` // key = lowercase(code)
	AllCodesDone   bool                         `json:"all_codes_done"`
	BagBlockedFull bool                         `json:"bag_blocked_full"`
	LastStatusNote string                       `json:"last_status_note,omitempty"`
	LastRunAt      int64                        `json:"last_run_at"`
}

// Settings chứa toàn bộ cấu hình của MOD X Auto Nhập Code.
type Settings struct {
	SocketPort         int    `json:"socket_port"`
	WebPort            int    `json:"web_port"`
	GameExePath        string `json:"game_exe_path,omitempty"`
	WindowWidth        int    `json:"window_width,omitempty"`
	WindowHeight       int    `json:"window_height,omitempty"`
	AutoArrangeWindows bool   `json:"auto_arrange_windows"`
	MaxTabs            int    `json:"max_tabs,omitempty"`
	MaxAccPerProxy     int    `json:"max_acc_per_proxy,omitempty"`
	AutoRotateProxy    bool   `json:"auto_rotate_proxy"`

	// Cài đặt lõi Nhập Mã Quà Tặng
	GiftCodes           []GiftCodeRule `json:"gift_codes"`
	DelayBetweenCodesMs int            `json:"delay_between_codes_ms"` // giãn cách giữa 2 mã trên cùng acc (ms)
	RetryPerCode        int            `json:"retry_per_code"`         // số lần thử lại khi timeout/mạng chập chờn
	CodeReplyTimeoutSec int            `json:"code_reply_timeout_sec"` // thời gian chờ phản hồi server sau gửi cmd=-125
	AutoStopWhenDone    bool           `json:"auto_stop_when_done"`    // nhập hết mã tự tắt tab xoay acc kế
	SkipAlreadyHandled  bool           `json:"skip_already_handled"`   // tự bỏ qua mã đã có trạng thái ok/used/invalid

	// Tự động vứt đồ theo ID (chuẩn Mod PC: bảo vệ SKH, sao pha lê, đồ nâng cấp & vật phẩm thiết yếu)
	DropItemEnabled bool   `json:"drop_item_enabled"`
	DropItemIDs     string `json:"drop_item_ids"`

	// Tốc độ & Tối ưu VPS
	GameSpeed   float64 `json:"game_speed"`
	CharSpeed   int     `json:"char_speed"`
	EcoMode     string  `json:"eco_mode"` // "maponly" | "lite" | "full" | "blackout"
	FpsLimit    int     `json:"fps_limit"`
	BlackScreen bool    `json:"black_screen"`
	Headless    bool    `json:"headless"`
	StaggerMs   int     `json:"stagger_ms"`
	CheckLagSec int     `json:"check_lag_sec"`
	PrivacyMode bool    `json:"privacy_mode,omitempty"`

	// Tự giải Captcha NRO (mặc định https://antibug.online/api/solve-text nếu để trống URL)
	CaptchaAutoSolve bool   `json:"captcha_auto_solve"`
	CaptchaAPIKey    string `json:"captcha_api_key"`
	CaptchaURL       string `json:"captcha_url"`

	// Thông báo Telegram
	TelegramToken   string `json:"telegram_token"`
	TelegramChatID  string `json:"telegram_chat_id"`
	TelegramEnabled bool   `json:"telegram_enabled"`
}

// DefaultSettings trả bộ cấu hình an toàn mặc định.
func DefaultSettings() Settings {
	return Settings{
		SocketPort:          DefaultSocketPort,
		WebPort:             DefaultWebPort,
		GameExePath:         "game\\NroClient250.exe",
		WindowWidth:         380,
		WindowHeight:        240,
		AutoArrangeWindows:  true,
		MaxTabs:             15,
		MaxAccPerProxy:      5,
		AutoRotateProxy:     true,
		GiftCodes:           []GiftCodeRule{},
		DelayBetweenCodesMs: 1100,
		RetryPerCode:        2,
		CodeReplyTimeoutSec: 6,
		AutoStopWhenDone:    true,
		SkipAlreadyHandled:  true,
		GameSpeed:           2.0,
		CharSpeed:           9,
		EcoMode:             "maponly",
		FpsLimit:            20,
		BlackScreen:         false,
		Headless:            true,
		StaggerMs:           1000,
		CheckLagSec:         45,
		CaptchaAutoSolve:    true,
		TelegramEnabled:     false,
	}
}

// GiftHistoryRecord lưu lịch sử từng lượt nhập mã quà tặng để đối soát & xuất file.
type GiftHistoryRecord struct {
	ID        string `json:"id"`
	Timestamp int64  `json:"timestamp"`
	Server    string `json:"server"`
	AccountID string `json:"account_id"`
	Username  string `json:"username"`
	CharID    int    `json:"char_id"`
	CharName  string `json:"char_name"`
	Code      string `json:"code"`
	Status    string `json:"status"` // ok | used | invalid | bag_full | skipped | error
	Message   string `json:"message,omitempty"`
	BagDelta  int    `json:"bag_delta,omitempty"`
}

// ProxyItem lưu thông tin 1 proxy HTTP hoặc SOCKS5.
type ProxyItem struct {
	ID          string `json:"id"`
	Raw         string `json:"raw"`
	Type        string `json:"type"` // "http" | "socks5"
	Host        string `json:"host"`
	Port        int    `json:"port"`
	Username    string `json:"username"`
	Password    string `json:"password"`
	Status      string `json:"status"` // "unknown" | "live" | "die"
	PingMs      int64  `json:"ping_ms"`
	LastCheckAt int64  `json:"last_check_at"`
}

// AccountRuntime trạng thái live trong RAM của từng tab game.
type AccountRuntime struct {
	AccountID     string `json:"account_id"`
	Running       bool   `json:"running"`
	Headless      bool   `json:"headless"`
	Connected     bool   `json:"connected"`
	Paused        bool   `json:"paused"`
	PID           int    `json:"pid"`
	HWND          uintptr `json:"-"`
	WindowTitle   string `json:"window_title,omitempty"`
	CharID        int    `json:"char_id"`
	CharName      string `json:"char_name"`
	Gender        int    `json:"gender"`
	MapID         int    `json:"map_id"`
	MapName       string `json:"map_name"`
	ZoneID        int    `json:"zone_id"`
	CX            int    `json:"cx"`
	CY            int    `json:"cy"`
	HP            int64  `json:"hp"`
	HPMax         int64  `json:"hp_max"`
	BagUsed       int    `json:"bag_used"`
	BagMax        int    `json:"bag_max"`
	BagFree       int    `json:"bag_free"`
	CurrentCode   string `json:"current_code,omitempty"`
	DoneCodes     int    `json:"done_codes"`
	TotalCodes    int    `json:"total_codes"`
	FSMState      string `json:"fsm_state"`
	StatusText    string `json:"status_text"`
	ActiveProxy   string `json:"active_proxy"`
	RamMB         int    `json:"ram_mb"`
	LastHeartbeat int64  `json:"last_heartbeat"`
	StartedAt     int64  `json:"started_at"`
	BlackScreen   bool   `json:"black_screen"`
	LastError     string `json:"last_error,omitempty"`
}

// AccountRow kết hợp Account cấu hình + AccountRuntime + tổng tiến độ mã cho bảng Web UI.
type AccountRow struct {
	Account      Account        `json:"account"`
	Runtime      AccountRuntime `json:"runtime"`
	Applicable   int            `json:"applicable"`
	PendingCount int            `json:"pending_count"`
	OkCount      int            `json:"ok_count"`
	UsedCount    int            `json:"used_count"`
	FailCount    int            `json:"fail_count"`
}

// DashboardSummary chỉ số tổng quan hiển thị trên thanh trạng thái Web QLTK.
type DashboardSummary struct {
	TotalAccounts   int  `json:"total_accounts"`
	RunningAccounts int  `json:"running_accounts"`
	OnlineAccounts  int  `json:"online_accounts"`
	DoneAccounts    int  `json:"done_accounts"`
	PendingAccounts int  `json:"pending_accounts"`
	TotalCodesOK    int  `json:"total_codes_ok"`
	TotalCodesUsed  int  `json:"total_codes_used"`
	TotalCodesFail  int  `json:"total_codes_fail"`
	ActiveCodes     int  `json:"active_codes"`
	BatchRunning    bool `json:"batch_running"`
	BatchHeadless   bool `json:"batch_headless"`
	SwarmRunning    bool `json:"swarm_running"`
	SwarmPID        int  `json:"swarm_pid"`
	SwarmRamMB      int  `json:"swarm_ram_mb"`
}

// LogEntry dòng nhật ký hệ thống hiển thị trên Web QLTK.
type LogEntry struct {
	Time      string `json:"time"`
	Level     string `json:"level"` // "info" | "ok" | "warn" | "err"
	AccountID string `json:"account_id,omitempty"`
	Username  string `json:"username,omitempty"`
	Message   string `json:"message"`
}

func NowMs() int64     { return time.Now().UnixMilli() }
func NowUnixMs() int64 { return time.Now().UnixMilli() }
