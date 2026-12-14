using System.Text.Json.Nodes;
using Coquena.Backends;
using Coquena.Contracts;
using Coquena.Downloads;
using Coquena.Models;
using Coquena.Projects;
using Coquena.Recipes;
using Coquena.Storage;

namespace Coquena.Servers;

public enum ServiceRecoveryChoice { Cancel, Retry, LastGood }

public sealed partial class ScopedServiceProcess
{
    // One lifecycle lease covers preparation, candidate and recovery. The snapshot
    // is captured before attempting the candidate, never reread from today's YAML.
    public async Task<string> RunAsync(string serviceId, bool restart, bool detached,
        Func<CancellationToken, Task<ScopedStartPlan>> prepare,
        Func<JsonObject, CancellationToken, Task<ScopedStartPlan>> restore,
        Func<string, bool, ServiceRecoveryChoice>? decide = null,
        CancellationToken cancellation = default, Func<bool>? forceRequested = null, StartFailureHook? hook = null,
        string? expectedInstanceId = null)
    {
        using var lease = Lease(serviceId);
        var running = ReconcileLocked(serviceId);
        var before = store.Read();
        if (PresetPublication.Service(before, serviceId)["publication-operation"] is not null)
            throw new StorageException("publication-pending", Messages.ServerReconcileBeforeStart.ToString());
        var activePath = store.RuntimeDocumentPath(serviceId, "active");
        var originalInstance = running ? before.Documents[activePath]["data"]!["instance-id"]!.GetValue<string>() : null;
        if (expectedInstanceId is not null && originalInstance != expectedInstanceId)
            throw new StorageException("instance-conflict", Messages.ServerInstanceChangedSinceConfirm.ToString());
        if (running && !restart) return originalInstance!;
        var good = before.Documents.GetValueOrDefault(store.RuntimeDocumentPath(serviceId, "last-good"))?["data"]?.DeepClone().AsObject();
        if (good is not null && good["service-id"]?.GetValue<string>() != serviceId)
            throw new StorageException("instance-conflict", Messages.ServerLastGoodVersionDoesNotMatchSelected.ToString());
        string? failedCandidate = null, failedCode = null;
        var recoveryResult = "not-attempted";
        var failedBefore = PresetPublication.Service(before, serviceId)["recovery"]?["candidate-failed"]?.GetValue<bool>() == true;
        var available = running;
        try
        {
            while (true)
            {
                var stoppedOriginal = false;
                var candidateId = Guid.NewGuid().ToString("D");
                try
                {
                    cancellation.ThrowIfCancellationRequested();
                    var plan = await prepare(cancellation);
                    plan = plan with { InstanceId = Guid.ParseExact(candidateId, "D") };
                    ValidatePlan(plan);
                    ValidateBindings(plan);
                    ResourceVerification.CheckPublishedResources(store, serviceId);
                    plan.ValidateIntent?.Invoke();
                    cancellation.ThrowIfCancellationRequested();
                    if (running) { StopLocked(serviceId, forceRequested, originalInstance); stoppedOriginal = true; available = false; }
                    var result = await StartLockedAsync(serviceId, plan, cancellation, forceRequested);
                    available = true;
                    RecordRecovery(serviceId, null, "candidate-succeeded", result);
                    if (failedBefore || failedCandidate is not null) ReportRecovery(serviceId, Messages.RecoveryCleared, warning: false);
                    return result;
                }
                catch (Exception failure) when (Recoverable(failure))
                {
                    var code = FailureCode(failure);
                    failedCandidate = candidateId; failedCode = code;
                    RecordRecovery(serviceId, code, "candidate-failed", candidateId);
                    // Failed preparation must never interrupt the original service.
                    if (running && !stoppedOriginal)
                    {
                        ReportRecovery(serviceId, Messages.RecoveryKeptPrevious(code));
                        if (!detached && decide?.Invoke(code, false) == ServiceRecoveryChoice.Retry) continue;
                        return originalInstance!;
                    }
                    if (ReconcileLocked(serviceId))
                        StopLocked(serviceId, forceRequested, candidateId);
                    running = false; available = false;
                    ReportRecovery(serviceId, Messages.ServerNewConfigurationDidNotStart.Format(code));
                    var choice = detached ? ServiceRecoveryChoice.LastGood : decide?.Invoke(code, good is not null) ?? ServiceRecoveryChoice.Cancel;
                    if (choice == ServiceRecoveryChoice.Retry) continue;
                    if (choice != ServiceRecoveryChoice.LastGood || good is null)
                    {
                        ReportRecovery(serviceId, Messages.RecoveryUnavailable);
                        throw;
                    }
                    recoveryResult = "failed";
                    var recoveryId = Guid.NewGuid().ToString("D");
                    try
                    {
                        cancellation.ThrowIfCancellationRequested();
                        var recovery = await restore(good.DeepClone().AsObject(), cancellation);
                        recovery = recovery with { InstanceId = Guid.ParseExact(recoveryId, "D"), ValidateIntent = null };
                        ValidatePlan(recovery);
                        ValidateBindings(recovery);
                        ResourceVerification.CheckPublishedResources(store, serviceId);
                        var result = await StartLockedAsync(serviceId, recovery, cancellation, forceRequested);
                        recoveryResult = "succeeded"; available = true;
                        RecordRecovery(serviceId, code, "last-good-succeeded", result);
                        ReportRecovery(serviceId, Messages.RecoveryFellBack);
                        return result;
                    }
                    catch (Exception recoveryFailure) when (Recoverable(recoveryFailure) || FailureCode(recoveryFailure) is
                        "invalid-start-plan" or "resource-content-conflict" or "resource-integrity-invalid" or "snapshot-resource-unavailable")
                    {
                        if (ReconcileLocked(serviceId)) StopLocked(serviceId, forceRequested, recoveryId);
                        RecordRecovery(serviceId, code, "last-good-failed", recoveryId, FailureCode(recoveryFailure));
                        ReportRecovery(serviceId, Messages.RecoveryFailed(FailureCode(recoveryFailure)));
                        if (FailureCode(recoveryFailure).Contains("integrity", StringComparison.Ordinal)) throw;
                        throw new StorageException("service-recovery-failed", Messages.ServerCandidateAndLastGoodVersionFailed.Format(code, FailureCode(recoveryFailure)), inner: recoveryFailure);
                    }
                }
                catch (Exception fatal) when (FailureCode(fatal).Contains("integrity", StringComparison.Ordinal) || FailureCode(fatal) is
                    "invalid-start-plan" or "invalid-endpoint" or "invalid-health-url" or "health-required" or "resource-content-conflict")
                {
                    failedCandidate = candidateId; failedCode = FailureCode(fatal);
                    RecordRecovery(serviceId, failedCode, "candidate-fatal", candidateId);
                    throw;
                }
            }
        }
        finally
        {
            if (failedCandidate is not null && hook is not null)
            {
                using var hookDiagnostic = new StringWriter();
                await hook.NotifyAsync(serviceId, failedCandidate, recoveryResult, available, failedCode!, hookDiagnostic);
                if (hookDiagnostic.ToString().Trim() is { Length: > 0 } message) ReportRecovery(serviceId, message);
            }
        }
    }

    private void RecordRecovery(string serviceId, string? failure, string result, string instanceId, string? recoveryFailure = null)
    {
        var state = store.Read(); var docs = RecipeRegistry.Next(state);
        var service = docs["local/recipes.json"]["data"]!["recipes"]!.AsArray()
            .SelectMany(recipe => recipe!["entities"]!.AsArray())
            .Single(entity => entity!["kind"]!.GetValue<string>() == "service" && entity["id"]!.GetValue<string>() == serviceId)!;
        service["recovery"] = new JsonObject { ["candidate-failed"] = failure is not null,
            ["diagnostic-code"] = failure, ["result"] = result, ["instance-id"] = instanceId,
            ["recovery-diagnostic-code"] = recoveryFailure, ["checked-at"] = DateTimeOffset.UtcNow.ToString("O") };
        store.Commit(state.Revision, docs);
    }

    private void ReportRecovery(string serviceId, string message, bool warning = true)
    {
        var line = Messages.ServerRecoveryLine.Format(message);
        (warning ? diagnostics ?? output : output)?.WriteLine(line);
        var path = store.Context.PathFor($"local/runtime/{serviceId}/recovery.log");
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.AppendAllText(path, $"{DateTimeOffset.UtcNow:O} {line}{Environment.NewLine}");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        { (diagnostics ?? output)?.WriteLine(Messages.ServerWarningCouldNotWriteRecoveryLog.ToString()); }
    }

    private static string FailureCode(Exception failure) => failure switch
    {
        StorageException e => e.Code, BackendException e => e.Code, RecipeException e => e.Code,
        DownloadException e => e.Code, ModelSourceException e => e.Code, ContractException e => e.Code, _ => "service-error"
    };

    private static bool Recoverable(Exception failure)
    {
        var code = FailureCode(failure);
        if (code.Contains("integrity", StringComparison.Ordinal)) return false;
        if (failure is StorageException)
            return code is "process-exited" or "health-timeout" or "backend-missing" or "unknown-resource" or "snapshot-resource-missing" or "endpoint-unavailable";
        return failure is BackendException or RecipeException or DownloadException or ModelSourceException or HttpRequestException or
            IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception;
    }
}
