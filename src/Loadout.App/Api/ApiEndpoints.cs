using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Loadout.Core.Confirmations;
using Loadout.Core.Execution;
using Loadout.Core.Integration;
using Loadout.Core.Library;
using Loadout.Core.Models;
using Loadout.Core.Storage;

namespace Loadout.App.Api;

/// <summary>Maps the loopback HTTP API (docs/API.md), consumed by the config UI and by agents.</summary>
public static class ApiEndpoints
{
    public static void MapLoadoutApi(this WebApplication app)
    {
        var api = app.MapGroup("/api");

        api.MapGet("/health", (IProfileStore profiles, IBaseStore baseStore) => Results.Ok(new
        {
            status = "ok",
            version = typeof(ApiEndpoints).Assembly.GetName().Version?.ToString(),
            pid = Environment.ProcessId,
            dataDirectory = LoadoutPaths.DataDirectory,
            profiles = profiles.GetAll().Count,
            baseActions = baseStore.Load().Actions.Count,
        }));

        // The base: actions that run before every profile with includeBase on. Not a profile itself.
        api.MapGet("/base", (IBaseStore baseStore) => Results.Ok(baseStore.Load()));

        api.MapPut("/base", (StartupBase value, IBaseStore baseStore) =>
        {
            baseStore.Save(value);
            return Results.Ok(value);
        });

        api.MapPost("/base/run", async (ProfileExecutor executor) =>
            Results.Ok(await executor.RunBaseAndRecordAsync()));

        // The global library: startable items that profile and base actions link to via libraryItemId.
        api.MapGet("/library", (LibraryService library) => Results.Ok(library.GetAll()));

        api.MapPost("/library", (LibraryItem item, LibraryService library) =>
        {
            if (!IsValid(item, out var error)) return Reject(error);
            var added = library.Add(item);
            return Results.Created($"/api/library/{added.Id}", added);
        });

        api.MapPut("/library/{id}", (string id, LibraryItem item, LibraryService library) =>
        {
            var target = item with { Id = id };
            if (!IsValid(target, out var error)) return Reject(error);
            library.Save(target);
            return Results.Ok(target);
        });

        // Deleting an item turns the links to it into standalone actions (two-phase confirm, like profile delete).
        api.MapDelete("/library/{id}", (string id, string? confirmToken, LibraryService library, ConfirmationService confirm) =>
        {
            if (library.Find(id) is not { } item) return Results.NotFound();

            var signature = ConfirmationService.Signature("library.delete", id);
            if (!confirm.TryConsume(confirmToken, signature))
            {
                var users = library.UsedBy(id);
                var summary = users.Count == 0
                    ? $"Delete library item '{item.Name}'."
                    : $"Delete library item '{item.Name}'; {string.Join(", ", users)} keep it as a standalone action.";
                return Results.Ok(new ConfirmationRequired(true, confirm.Issue(signature), summary));
            }

            library.Remove(id);
            return Results.Ok(new OperationResult(true));
        });

        api.MapGet("/profiles", (IProfileStore profiles) =>
            Results.Ok(profiles.GetAll().Select(ProfileSummary.From)));

        api.MapGet("/profiles/{id}", (string id, IProfileStore profiles) =>
            profiles.Find(id) is { } profile ? Results.Ok(profile) : Results.NotFound());

        api.MapPost("/profiles", (Profile profile, IProfileStore profiles) =>
        {
            if (!IsValid(profile, out var error)) return Results.BadRequest(new OperationResult(false, null, error));
            if (profiles.Find(profile.Id) is not null)
                return Results.Conflict(new OperationResult(false, null, $"A profile with id '{profile.Id}' already exists."));
            profiles.Save(profile);
            return Results.Created($"/api/profiles/{profile.Id}", profile);
        });

        api.MapPut("/profiles/{id}", (string id, Profile profile, IProfileStore profiles) =>
        {
            var target = profile with { Id = id };
            if (!IsValid(target, out var error)) return Results.BadRequest(new OperationResult(false, null, error));
            profiles.Save(target);
            return Results.Ok(target);
        });

        // Deleting a profile is destructive (two-phase confirm): first call issues a token, second consumes it.
        api.MapDelete("/profiles/{id}", (string id, string? confirmToken, IProfileStore profiles, ConfirmationService confirm) =>
        {
            var profile = profiles.Find(id);
            if (profile is null) return Results.NotFound();

            var signature = ConfirmationService.Signature("profile.delete", id);
            if (!confirm.TryConsume(confirmToken, signature))
                return Results.Ok(new ConfirmationRequired(true, confirm.Issue(signature), $"Delete profile '{profile.Name}'."));

            profiles.Remove(id);
            return Results.Ok(new OperationResult(true));
        });

        api.MapPost("/profiles/{id}/run", async (string id, IProfileStore profiles, ProfileExecutor executor) =>
        {
            var profile = profiles.Find(id);
            if (profile is null) return Results.NotFound();
            return Results.Ok(await executor.RunAndRecordAsync(profile));
        });

        api.MapGet("/history", (int? take, IHistoryStore history) =>
            Results.Ok(history.GetRecent(take ?? 50)));

        // Integration registration (see docs/INTEGRATION.md). Loadout owns the decision, so an
        // agent cannot add an app silently: the first call previews the change and issues a single-use
        // token; the app is only added when that token is resubmitted (same two-phase rule as delete).
        api.MapPost("/register", (RegisterRequestBody? body, string? confirmToken, IProfileRegistrar registrar, ConfirmationService confirm) =>
        {
            if (body is null) return Reject("A registration body is required.");
            if (string.IsNullOrWhiteSpace(body.AppId)) return Reject("Registration is missing 'appId'.");
            if (string.IsNullOrWhiteSpace(body.Name)) return Reject("Registration is missing 'name'.");
            if (string.IsNullOrWhiteSpace(body.Target)) return Reject("Registration is missing 'target'.");

            // No destination at all is a valid request: the app is only recognized (kept in the library),
            // which is what the confirmation window's "Just recognize" sends.
            var targets = body.ToTargets();

            var signature = ConfirmationService.Signature("integration.register", RegisterSignature(body.AppId, body.Target, targets));
            if (!confirm.TryConsume(confirmToken, signature))
                return Results.Ok(new ConfirmationRequired(true, confirm.Issue(signature), DescribeRegistration(body.Name, targets)));

            var outcome = registrar.Apply(body.ToRequest(), targets);
            return Results.Ok(new RegistrationResponse(true, outcome, SummarizeRegistration(outcome)));
        });
    }

    private static IResult Reject(string error) => Results.BadRequest(new OperationResult(false, null, error));

    // Bind the confirmation token to the exact app and destinations so it cannot be replayed to register a
    // different app, or the same app into profiles (or the base) the caller never previewed.
    private static string RegisterSignature(string appId, string target, RegistrationTargets targets) =>
        $"{appId}|{target}|{targets.IncludeBase}|{string.Join(',', targets.ProfileIds.OrderBy(p => p, StringComparer.OrdinalIgnoreCase))}";

    private static string DescribeRegistration(string? name, RegistrationTargets targets)
    {
        if (targets.IsLibraryOnly) return $"Keep '{name}' in the library, without adding it to a profile.";

        IEnumerable<string> destinations = targets.IncludeBase ? ["base", .. targets.ProfileIds] : targets.ProfileIds;
        return $"Add '{name}' to: {string.Join(", ", destinations)}.";
    }

    private static string SummarizeRegistration(RegistrationOutcome outcome)
    {
        var parts = new List<string>();
        if (outcome.AddedToBase) parts.Add("added to base");
        if (outcome.AlreadyInBase) parts.Add("already in base");
        if (outcome.AddedTo.Count > 0) parts.Add($"added to {string.Join(", ", outcome.AddedTo)}");
        if (outcome.AlreadyPresentIn.Count > 0) parts.Add($"already in {string.Join(", ", outcome.AlreadyPresentIn)}");
        if (outcome.UnknownProfileIds.Count > 0) parts.Add($"unknown: {string.Join(", ", outcome.UnknownProfileIds)}");
        if (outcome.LibraryItemId is { } item)
            parts.Add(outcome.AddedToLibrary ? $"kept in the library as '{item}'" : $"already in the library as '{item}'");
        return parts.Count > 0 ? string.Join("; ", parts) : "No changes.";
    }

    private static bool IsValid(LibraryItem item, out string error)
    {
        if (string.IsNullOrWhiteSpace(item.Name)) { error = "Library item name is required."; return false; }
        if (string.IsNullOrWhiteSpace(item.Target)) { error = "Library item target is required."; return false; }
        error = "";
        return true;
    }

    private static bool IsValid(Profile profile, out string error)
    {
        if (string.IsNullOrWhiteSpace(profile.Id)) { error = "Profile id is required."; return false; }
        if (string.IsNullOrWhiteSpace(profile.Name)) { error = "Profile name is required."; return false; }
        error = "";
        return true;
    }
}
