using System.Text.Json;
using System.Text.Json.Serialization;

namespace Coquena.Contracts;

// IDs are opaque GUIDs. Names and paths never reconnect a broken reference.
public sealed record BackendSelection(string Kind, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Guid? BackendId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Origin = null, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Variant = null);
public sealed record BackendRecord(Guid Id, string Build, string Version, string Origin,
    string Repository, string Variant, string Family, string Platform, string ServerPath,
    bool TracksLatest = false, bool Pinned = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? InstallationDirectory = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Name = null,
    string Ownership = "managed", string[]? OwnedFiles = null, bool RemovalPending = false)
{
    // Inventories are values across serialization/recovery, not array identities.
    public bool Equals(BackendRecord? other) => other is not null && Id == other.Id && Build == other.Build &&
        Version == other.Version && Origin == other.Origin && Repository == other.Repository && Variant == other.Variant &&
        Family == other.Family && Platform == other.Platform && ServerPath == other.ServerPath && TracksLatest == other.TracksLatest &&
        Pinned == other.Pinned && InstallationDirectory == other.InstallationDirectory && Name == other.Name && Ownership == other.Ownership &&
        RemovalPending == other.RemovalPending && (OwnedFiles is null ? other.OwnedFiles is null : other.OwnedFiles is not null && OwnedFiles.SequenceEqual(other.OwnedFiles));
    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Id); hash.Add(Build); hash.Add(Version); hash.Add(Origin); hash.Add(Repository); hash.Add(Variant);
        hash.Add(Family); hash.Add(Platform); hash.Add(ServerPath); hash.Add(TracksLatest); hash.Add(Pinned);
        hash.Add(InstallationDirectory); hash.Add(Name); hash.Add(Ownership); hash.Add(RemovalPending);
        if (OwnedFiles is not null) foreach (var file in OwnedFiles) hash.Add(file);
        return hash.ToHashCode();
    }
}
public sealed record ContentIdentity(string Algorithm, string Domain, string Value);
public sealed record RemoteFile(string Path, long? Size, ContentIdentity? Identity = null);
public sealed record RemoteSelection(string Repository, string RequestedRevision,
    string Commit, RemoteFile[] Files);
public sealed record InstalledFile(string RemotePath, string LocalPath, long Size,
    ContentIdentity? Integrity = null, DateTimeOffset? LastWriteUtc = null);
public sealed record LocalFileCheck(string LocalPath, string Status, ContentIdentity? Observed, MessageData? Diagnostic);
public sealed record LocalIntegrityCheck(DateTimeOffset CheckedAt, string Status, bool SetBaseline, LocalFileCheck[] Files);
public sealed record InformativeMatch(RemoteSelection Candidate, string[] Reasons, DateTimeOffset SelectedAt);
public sealed record ModelUpdateAction(string TargetPath, string? SourcePath, string Action);
public sealed record ModelUpdatePlan(RemoteSelection Installed, RemoteSelection Target,
    string TargetName, ModelUpdateAction[] Actions, bool ExplicitChoice);
public sealed record ModelUpdateObservation(DateTimeOffset LastAttempt, DateTimeOffset? LastSuccess,
    string State, MessageData Diagnostic, string? LastSuccessfulState, ModelUpdatePlan? Plan,
    RemoteSelection? Followed = null, MessageData? LastSuccessfulDiagnostic = null, string? FollowedName = null);
// One unit, ordered files (first shard first), empty initial model configuration.
public sealed record ModelRecord(Guid Id, string Name, RemoteSelection? Selection,
    InstalledFile[] Files, Dictionary<string, string> Parameters,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? InstallationDirectory = null,
    string Ownership = "managed",
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? CompanionType = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] LocalIntegrityCheck? IntegrityCheck = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DateTimeOffset? RefreshedAt = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DateTimeOffset? BaselineAt = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] InformativeMatch? InformativeMatch = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ModelUpdateObservation? Update = null,
    bool RemovalPending = false);
public sealed record PresetRecord(Guid Id, string Name, Guid? ModelId,
    Dictionary<string, string> Parameters,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Dictionary<string, Guid>? Bindings = null);
public sealed record ServerRecord(Guid Id, string Name, [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] BackendSelection? Backend,
    Guid[] PresetIds, Dictionary<string, JsonElement> Parameters,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] LogRetention? LogRetention = null);
public sealed record ServersDocument(int SchemaVersion, ServerRecord[] Servers);
public sealed record BackendRetention(int MaxBuilds,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool Own = false);
public sealed record BackendRetentionJournal(int SchemaVersion, BackendRecord[] Pending);
public sealed record LogRetention(long MaxBytes);
public sealed record LastLogDocument(int SchemaVersion, Guid ServerId, Guid InstanceId, string LogPath);
public sealed record ObserverPreferences(int RetryInitialSeconds = 1, int RetryMaxSeconds = 30,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] double? IntervalSeconds = null)
{
    // Without its own interval each observer keeps its default pace.
    public TimeSpan Interval(TimeSpan fallback) => IntervalSeconds is double seconds ? TimeSpan.FromSeconds(seconds) : fallback;
    public bool OwnRetry => RetryInitialSeconds != 1 || RetryMaxSeconds != 30;
    public ObserverPreferences? OrNull() => OwnRetry || IntervalSeconds is not null ? this : null;
}
public sealed record ConfigDocument(int SchemaVersion, Guid? DefaultServerId,
    BackendSelection? DefaultBackend, BackendRetention BackendRetention,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] LogRetention? LogRetention = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? BackendsDirectory = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ModelsDirectory = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ObserverPreferences? Observer = null,
    // Retired: accepted when reading an older config.json and never written back.
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Always)] int? InferenceHistoryLimit = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? FilterMonitoringLogs = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string[]? HiddenBarResources = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Language = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? UpdateCheck = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? TuiColors = null);
public sealed record ModelsDocument(int SchemaVersion, ModelRecord[] Models);
public sealed record BackendsDocument(int SchemaVersion, BackendRecord[] Backends);
public sealed record BackendUpdateCandidate(string Build, RemoteFile[] Artifacts,
    string Compatibility, MessageData Diagnostic);
public sealed record BackendUpdateObservation(string Origin, string Variant, string Platform,
    Guid BackendId, string InstalledBuild, DateTimeOffset CheckedAt, string State,
    MessageData Diagnostic, BackendUpdateCandidate? Candidate);
public sealed record BackendUpdatesDocument(int SchemaVersion, BackendUpdateObservation[] Updates);
public sealed record PresetsDocument(int SchemaVersion, PresetRecord[] Presets);
public sealed record InstanceDocument(int SchemaVersion, Guid InstanceId, Guid ServerId,
    Guid BackendId, string Build, int Pid, string Mode, string Host, int Port,
    bool Metrics, Guid[] PresetIds, Guid[] ResourceIds, string IniPath, string LogPath,
    long? ProcessCreated = null, string? ExecutablePath = null);
public sealed record TransferRecord(string SourcePath, string PartialPath, string DestinationPath,
    long ConfirmedBytes, long? ExpectedSize, ContentIdentity? Identity,
    string? ETag, string? LastModified, string State, ContentIdentity? LocalIntegrity = null,
    DateTimeOffset? VerifiedWriteUtc = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ContentIdentity? CheckpointIntegrity = null);
// Exactly one pinned resource selection; no expiring URL or credentials persisted.
public sealed record BackendDownloadSelection(string Origin, string Release, string Family,
    string Variant, string Platform, RemoteFile[] Artifacts);
public sealed record OperationDocument(int SchemaVersion, Guid Id, string ResourceKind,
    string Name, RemoteSelection? ModelSelection, BackendDownloadSelection? BackendSelection,
    TransferRecord[] Files, string State, string Phase, DateTimeOffset UpdatedAt,
    string? Diagnostic, BackendInstallPlan? BackendInstall = null, ModelInstallPlan? ModelInstall = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ScopePublicationPlan? ScopePublication = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] TransferExecutor? Executor = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] TransferIncident? LastIncident = null,
    // Set once when the operation is created; older operations do not have it.
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DateTimeOffset? CreatedAt = null);

public sealed record TransferIncident(string Reason, int FileIndex, long Offset, int ConsecutiveFailures,
    int RetryLimit, long WaitMilliseconds, DateTimeOffset At);

public sealed record TransferExecutor(int Pid, long StartedAtUtcTicks, string Executable);

public sealed record ScopePublicationPlan(Guid ResourceId, Guid InstallationId, string Origin,
    string[] RequiredFiles,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] System.Text.Json.Nodes.JsonObject? ExternalPrevious = null);

public sealed record ModelInstallPlan(Guid ModelId, InstalledFile[]? VerifiedFiles = null,
    int MovedFiles = 0, int MovingFile = -1,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? InstallationDirectory = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ModelRecord? Previous = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] InstalledFile[]? RollbackFiles = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ModelRecord? ExternalPrevious = null);

public sealed record BackendInstallPlan(string RequestedRelease, Guid BackendId,
    BackendRecord? Previous, BackendRecord? PreviousLatest, string Slot,
    string? ServerRelativePath = null, string? Version = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? InstallationDirectory = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] BackendUpdateObservation? Upgrade = null,
    string[]? OwnedFiles = null);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,

    WriteIndented = true, RespectRequiredConstructorParameters = true,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow)]
[JsonSerializable(typeof(BackendRecord))]
[JsonSerializable(typeof(BackendRetentionJournal))]
[JsonSerializable(typeof(ModelRecord))]
[JsonSerializable(typeof(RemoteSelection))]
[JsonSerializable(typeof(PresetRecord))]
[JsonSerializable(typeof(ServersDocument))]
[JsonSerializable(typeof(ConfigDocument))]
[JsonSerializable(typeof(InstanceDocument))]
[JsonSerializable(typeof(LastLogDocument))]
[JsonSerializable(typeof(OperationDocument))]
[JsonSerializable(typeof(ModelsDocument))]
[JsonSerializable(typeof(BackendsDocument))]
[JsonSerializable(typeof(BackendUpdatesDocument))]
[JsonSerializable(typeof(PresetsDocument))]
[JsonSerializable(typeof(Coquena.Configuration.ParametersDocument))]
public partial class ContractJsonContext : JsonSerializerContext;
