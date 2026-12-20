export enum DownloadClientType {
  Torrent = 'Torrent',
  Usenet = 'Usenet',
}

export enum DownloadClientTypeName {
  qBittorrent = 'qBittorrent',
  Deluge = 'Deluge',
  Transmission = 'Transmission',
  uTorrent = 'uTorrent',
  rTorrent = 'rTorrent',
  Sabnzbd = 'Sabnzbd',
  Amule = 'Amule',
}

export enum DownloadClientAuthField {
  Username = 'Username',
  Password = 'Password',
  ApiKey = 'ApiKey',
  HttpAuthUsername = 'HttpAuthUsername',
  HttpAuthPassword = 'HttpAuthPassword',
}

export enum HttpAuthType {
  Basic = 'Basic',
  Digest = 'Digest',
}

export enum DownloadClientCapability {
  QueueCheck = 'QueueCheck',
  FileBlocking = 'FileBlocking',
  OrphanClaims = 'OrphanClaims',
  SeedingCleanup = 'SeedingCleanup',
  Unlinked = 'Unlinked',
  TagFiltering = 'TagFiltering',
  SeedersFiltering = 'SeedersFiltering',
  DeadTorrent = 'DeadTorrent',
  IgnoreSeeders = 'IgnoreSeeders',
  ErrorRecovery = 'ErrorRecovery',
  CategoryChange = 'CategoryChange',
  Tagging = 'Tagging',
  FloodTags = 'FloodTags',
  UnlinkedFilter = 'UnlinkedFilter',
  SeedingFilter = 'SeedingFilter',
  AltSpeedLimit = 'AltSpeedLimit',
  MetadataStall = 'MetadataStall',
  FileListing = 'FileListing',
  ClientClaimedPaths = 'ClientClaimedPaths',
}

export enum NotificationProviderType {
  Notifiarr = 'Notifiarr',
  Apprise = 'Apprise',
  Ntfy = 'Ntfy',
  Pushover = 'Pushover',
  Telegram = 'Telegram',
  Discord = 'Discord',
  Gotify = 'Gotify',
  Webhook = 'Webhook',
  Email = 'Email',
}

export enum AppriseMode {
  Api = 'Api',
  Cli = 'Cli',
}

export enum CertificateValidationType {
  Enabled = 'Enabled',
  DisabledForLocalAddresses = 'DisabledForLocalAddresses',
  Disabled = 'Disabled',
}

export enum LogEventLevel {
  Verbose = 'Verbose',
  Debug = 'Debug',
  Information = 'Information',
  Warning = 'Warning',
  Error = 'Error',
  Fatal = 'Fatal',
}

export enum ScheduleUnit {
  Seconds = 'Seconds',
  Minutes = 'Minutes',
  Hours = 'Hours',
}

export enum PatternMode {
  Exclude = 'Exclude',
  Include = 'Include',
}

export enum BlocklistType {
  Blacklist = 'Blacklist',
  Whitelist = 'Whitelist',
}

export enum TorrentPrivacyType {
  Public = 'Public',
  Private = 'Private',
  Both = 'Both',
}

export enum QueueRuleContentType {
  All = 'All',
  New = 'New',
  Upgrade = 'Upgrade',
}

export enum WebhookMethod {
  Post = 'Post',
  Put = 'Put',
}

export enum EmailEncryption {
  Preferred = 'Preferred',
  Always = 'Always',
  Never = 'Never',
}

export enum NtfyAuthenticationType {
  None = 'None',
  BasicAuth = 'BasicAuth',
  AccessToken = 'AccessToken',
}

export enum NtfyPriority {
  Min = 'Min',
  Low = 'Low',
  Default = 'Default',
  High = 'High',
  Max = 'Max',
}

export enum PushoverPriority {
  Lowest = 'Lowest',
  Low = 'Low',
  Normal = 'Normal',
  High = 'High',
  Emergency = 'Emergency',
}

export enum JobType {
  QueueCleaner = 'QueueCleaner',
  MalwareBlocker = 'MalwareBlocker',
  DownloadCleaner = 'DownloadCleaner',
  BlacklistSynchronizer = 'BlacklistSynchronizer',
  Seeker = 'Seeker',
  CustomFormatScoreSyncer = 'CustomFormatScoreSyncer',
}

export enum SelectionStrategy {
  BalancedWeighted = 'BalancedWeighted',
  OldestSearchFirst = 'OldestSearchFirst',
  OldestSearchWeighted = 'OldestSearchWeighted',
  NewestFirst = 'NewestFirst',
  NewestWeighted = 'NewestWeighted',
  Random = 'Random',
  CustomFormatGapWeighted = 'CustomFormatGapWeighted',
}

export enum SonarrSearchMode {
  Auto = 'Auto',
  Season = 'Season',
  Episode = 'Episode',
}

export enum RadarrReleaseGate {
  ReleaseDate = 'ReleaseDate',
  ArrAvailability = 'ArrAvailability',
}

export enum SearchCommandStatus {
  Pending = 'Pending',
  Started = 'Started',
  Completed = 'Completed',
  Failed = 'Failed',
  TimedOut = 'TimedOut',
}

export enum DeleteReason {
  None = 'None',
  Stalled = 'Stalled',
  FailedImport = 'FailedImport',
  DownloadingMetadata = 'DownloadingMetadata',
  SlowSpeed = 'SlowSpeed',
  SlowTime = 'SlowTime',
  AllFilesSkipped = 'AllFilesSkipped',
  AllFilesSkippedByQBit = 'AllFilesSkippedByQBit',
  AllFilesBlocked = 'AllFilesBlocked',
  AtLeastOneFileBlocked = 'AtLeastOneFileBlocked',
  DownloadFailed = 'DownloadFailed',
  Errored = 'Errored',
}

export enum InstanceType {
  Sonarr = 'Sonarr',
  Radarr = 'Radarr',
  Lidarr = 'Lidarr',
  Readarr = 'Readarr',
  Chaptarr = 'Chaptarr',
  Whisparr = 'Whisparr',
  Sportarr = 'Sportarr',
  LazyLibrarian = 'LazyLibrarian',
}

export type ArrType = 'sonarr' | 'radarr' | 'lidarr' | 'readarr' | 'chaptarr' | 'whisparr' | 'sportarr' | 'lazylibrarian';

export enum SeedingRuleAction {
  Delete = 'Delete',
  Stop = 'Stop',
}

export enum EventSeverity {
  Test = 'Test',
  Information = 'Information',
  Warning = 'Warning',
  Important = 'Important',
  Error = 'Error',
}

export enum StrikeType {
  Stalled = 'Stalled',
  DownloadingMetadata = 'DownloadingMetadata',
  FailedImport = 'FailedImport',
  SlowSpeed = 'SlowSpeed',
  SlowTime = 'SlowTime',
  DeadTorrent = 'DeadTorrent',
}

// Quartz trigger states as JobManagementService spells them on the wire.
export enum JobStatus {
  Scheduled = 'Scheduled',
  Paused = 'Paused',
  Complete = 'Complete',
  Error = 'Error',
  Running = 'Running',
  NotScheduled = 'Not Scheduled',
  NotFound = 'Not Found',
  Unknown = 'Unknown',
}

export enum EventType {
  FailedImportStrike = 'FailedImportStrike',
  StalledStrike = 'StalledStrike',
  DownloadingMetadataStrike = 'DownloadingMetadataStrike',
  SlowSpeedStrike = 'SlowSpeedStrike',
  SlowTimeStrike = 'SlowTimeStrike',
  DeadTorrentStrike = 'DeadTorrentStrike',
  ErroredStrike = 'ErroredStrike',
  QueueItemDeleted = 'QueueItemDeleted',
  DownloadCleaned = 'DownloadCleaned',
  CategoryChanged = 'CategoryChanged',
  DownloadMarkedForDeletion = 'DownloadMarkedForDeletion',
  SearchTriggered = 'SearchTriggered',
  StrikeReset = 'StrikeReset',
  ForceImported = 'ForceImported',
  DownloadStopped = 'DownloadStopped',
  SeekerCycleCompleted = 'SeekerCycleCompleted',
  OrphanedFileMoved = 'OrphanedFileMoved',
  OrphanedFilePurged = 'OrphanedFilePurged',
}
