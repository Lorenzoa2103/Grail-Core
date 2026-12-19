/**
 * Data Transfer Objects matching Grail.Backend (Task 12)
 * and Grail.Core snapshot/crypto contracts (Tasks 9-11).
 * The backend never serves cleartext reports; all report payloads are
 * AES-256-GCM envelopes decrypted strictly client-side in the browser.
 */

export interface HealthResponseDto {
  status: string;
  service: string;
  version: string;
  timestamp_utc: string;
}

export interface AgentLinkWakeRecordDto {
  id: string;
  device_id: string;
  channel: string;
  delivery_mode: string;
  magic_packet_sent: boolean;
  status: string;
  message: string;
  reason: string | null;
  outcome_note: string | null;
  requested_utc: string;
  updated_utc: string;
  verified_online_utc: string | null;
}

export interface DevicePowerStatusDto {
  device_id: string;
  state: 'online' | 'standby' | 'hibernate' | 'unknown' | string;
  last_contact_utc: string;
  last_power_event_utc: string | null;
  last_power_event_title: string | null;
  last_power_event_source: string | null;
  last_wake_request: AgentLinkWakeRecordDto | null;
}

export interface RemoteCommandRecordDto {
  id: string;
  device_id: string;
  tool_name: string;
  status: 'pending' | 'dispatched' | 'completed' | 'failed' | 'denied' | 'awaiting_whatsapp_confirmation' | 'expired' | string;
  whatsapp_confirmed: boolean;
  confirmation_tier: string | null;
  policy_decision: string | null;
  whatsapp_summary: string | null;
  dashboard_detail: string | null;
  error_code: string | null;
  duration_ms: number | null;
  created_utc: string;
  expires_utc: string;
  dispatched_utc: string | null;
  completed_utc: string | null;
}

export interface RemoteChannelStatusDto {
  device_id: string;
  connected: boolean;
  active_pollers: number;
  last_poll_utc: string | null;
  last_command_utc: string | null;
  pending_commands: number;
  recent_commands: RemoteCommandRecordDto[];
}

export interface Pc2ScreenStatusDto {
  device_id: string;
  lease_active: boolean;
  frame_available: boolean;
  privacy_paused: boolean;
  privacy_reason: string | null;
  last_frame_seq: number | null;
  last_frame_utc: string | null;
}

export interface Pc2ScreenFrameDto {
  device_id: string;
  frame_seq: number;
  captured_utc: string;
  privacy_paused: boolean;
  privacy_reason: string | null;
  active_window_title: string | null;
  content_type: string;
  width: number;
  height: number;
  frame_sha256_prefix: string | null;
  algorithm: string;
  nonce_base64: string | null;
  ciphertext_base64: string | null;
  tag_base64: string | null;
}

export interface Pc2ScreenFrameResponseDto {
  device_id: string;
  lease_active: boolean;
  frame_available: boolean;
  privacy_paused: boolean;
  privacy_reason: string | null;
  kill_switch_engaged: boolean;
  frame: Pc2ScreenFrameDto | null;
}

export interface Pc2TelemetryDto {
  device_id: string;
  observer_enabled: boolean;
  observer_last_check_utc: string | null;
  observer_alerts_count: number;
  observer_summary: string;
  perception_enabled: boolean;
  perception_reminders_count: number;
  perception_summary: string;
  eyes_state: 'watching' | 'paused_privacy' | 'blocked_killswitch' | 'off' | string;
  eyes_privacy_reason: string | null;
  screen_projection_enabled: boolean;
  screen_projection_active: boolean;
  kill_switch_engaged: boolean;
  tailscale_installed: boolean;
  tailscale_connected: boolean;
  tailscale_state: string;
  tailscale_summary: string;
  updated_utc: string;
  rustdesk_installed?: boolean;
  rustdesk_running?: boolean;
  rustdesk_state?: string | null;
  rustdesk_id?: string | null;
  rustdesk_server_mode?: 'public' | 'custom' | string | null;
  rustdesk_summary?: string | null;
  remote_route_active?: 'tailscale_direct' | 'none' | string | null;
  tailscale_direct_active?: boolean;
  tailscale_direct_url?: string | null;
  tailscale_dns_name?: string | null;
  camera_running?: boolean;
  camera_summary?: string | null;
}

export interface Pc2OverviewDto {
  device_id: string;
  server_utc: string;
  device_status: DevicePowerStatusDto | null;
  remote_status: RemoteChannelStatusDto;
  telemetry: Pc2TelemetryDto | null;
  latest_report: EncryptedReportMetadataDto | null;
}

export interface Pc2KillSwitchResponseDto {
  device_id: string;
  kill_switch_requested: boolean;
  command: RemoteCommandRecordDto | null;
  message: string;
}

/**
 * Task 65: token effimero Gemini Live coniato dal backend.
 * Solo token usa-e-getta Google: la chiave Gemini vera resta sul server.
 */
export interface GeminiLiveTokenDto {
  token: string;
  model: string;
  expires_utc: string;
  new_session_expires_utc: string;
  max_session_seconds: number;
}

export interface Pc2ChatMessageItem {
  id: string;
  role: 'user' | 'assistant' | 'system';
  text: string;
  status?: string;
  timestampUtc: string;
}

export interface ApiErrorResponse {
  error: string;
  message: string;
}

export interface EncryptedReportMetadataDto {
  id: string;
  device_id: string;
  sequence: number;
  snapshot_id: string;
  format_version: string;
  captured_utc: string;
  received_utc: string;
  content_sha256: string;
  previous_chain_hash: string;
  chain_hash: string;
  payload_bytes: number;
}

export interface ReportKdfMetadata {
  algorithm: string;
  iterations: number;
  salt_base64: string;
}

export interface WrappedKeyMetadata {
  algorithm: string;
  nonce_base64: string;
  wrapped_key_base64: string;
  tag_base64: string;
}

export interface EncryptedCipherPayload {
  algorithm: string;
  nonce_base64: string;
  ciphertext_base64: string;
  tag_base64: string;
}

export interface EncryptedReportEnvelope {
  format_version: string;
  sequence: number;
  snapshot_id: string;
  captured_utc: string;
  content_sha256: string;
  previous_chain_hash: string;
  chain_hash: string;
  kdf: ReportKdfMetadata;
  key_wrap: WrappedKeyMetadata;
  cipher: EncryptedCipherPayload;
}

export interface EncryptedReportRecordDto {
  id: string;
  device_id: string;
  received_utc: string;
  envelope: EncryptedReportEnvelope;
}

export interface BackendAuditEntryDto {
  id: number;
  timestamp_utc: string;
  method: string;
  path: string;
  key_id: string;
  role: string;
  status_code: number;
  outcome: string;
  summary: string;
}

export interface HardwareSnapshot {
  cpu_name: string;
  architecture: string;
  logical_processors: number;
  total_memory_mb: number | null;
  available_memory_mb: number | null;
  gpus: string[];
}

export interface WindowsBuildSnapshot {
  os_description: string;
  product_name: string;
  edition_id: string;
  display_version: string;
  current_build: string;
  ubr: number | null;
  os_version: string;
  uptime_minutes: number;
}

export interface DriverSnapshot {
  name: string;
  display_name: string;
  status: string;
  service_type: string;
  start_type: string;
  image_path: string | null;
}

export interface InstalledAppSnapshot {
  name: string;
  version: string;
  publisher: string;
  install_date: string | null;
}

export interface ServiceSnapshot {
  name: string;
  display_name: string;
  status: string;
  start_type: string;
}

export interface NetworkInterfaceSnapshot {
  name: string;
  description: string;
  interface_type: string;
  operational_status: string;
  speed_mbps: number | null;
  ip_addresses: string[];
  gateway_addresses: string[];
  dns_addresses: string[];
}

export interface DiskSnapshot {
  name: string;
  drive_type: string;
  format: string;
  total_gb: number;
  free_gb: number;
  used_percent: number;
}

export interface RecentErrorSnapshot {
  log_name: string;
  time_utc: string;
  level: string;
  source: string;
  event_id: number;
  message: string;
}

export interface SystemSnapshot {
  schema_version: string;
  snapshot_id: string;
  captured_utc: string;
  app_version: string;
  redacted: boolean;
  hardware: HardwareSnapshot;
  windows_build: WindowsBuildSnapshot;
  drivers: DriverSnapshot[];
  installed_apps: InstalledAppSnapshot[];
  services: ServiceSnapshot[];
  network: NetworkInterfaceSnapshot[];
  disks: DiskSnapshot[];
  recent_errors: RecentErrorSnapshot[];
}

export type ApiErrorKind =
  | 'not_configured'
  | 'auth_missing'
  | 'auth_invalid'
  | 'auth_revoked'
  | 'forbidden'
  | 'rate_limited'
  | 'not_found'
  | 'network'
  | 'cors_blocked'
  | 'backend_unreachable'
  | 'server'
  | 'unknown';

export interface NormalizedApiError {
  kind: ApiErrorKind;
  status: number;
  errorCode: string;
  message: string;
  retryAfterSeconds: number | null;
}

export interface DecryptedReportResult {
  ok: boolean;
  snapshot?: SystemSnapshot;
  fileName?: string;
  chainVerified?: boolean;
  errorMessage?: string;
}

export type DiffChangeKind = 'added' | 'removed' | 'changed';

export interface DiffChangeItem {
  section: string;
  kind: DiffChangeKind;
  name: string;
  detail: string;
}

export interface SnapshotDiffSummary {
  fromSnapshotId: string;
  toSnapshotId: string;
  fromCapturedUtc: string;
  toCapturedUtc: string;
  totalChanges: number;
  addedCount: number;
  removedCount: number;
  changedCount: number;
  items: DiffChangeItem[];
}

