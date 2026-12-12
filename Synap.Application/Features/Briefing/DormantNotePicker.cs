using Synap.Domain;
using Synap.Shared.Application.Interfaces;

namespace Synap.Application.Features.Briefing;

/// <summary>
/// Las notas dormidas que vuelven a importar porque se relacionan con algo que el usuario ha
/// creado o editado recientemente (smart-resurfacing, Decisión 5). Lo usan el briefing y la vista
/// «Hoy» (vista-hoy design.md D3), para que «rescatar una nota» tenga una sola definición.
///
/// Devuelve lista vacía si no hay motivos, no hay candidatas, o el ai-service no responde en el
/// tiempo acotado: rescatar nunca impide mostrar lo demás.
/// </summary>
public interface IDormantNotePicker
{
    /// <summary>Como mucho <paramref name="limit"/> notas dormidas rescatadas, con la nota reciente que las trae.</summary>
    Task<IReadOnlyList<BriefingResurfacedNote>> PickAsync(
        Guid userId, DateTime nowUtc, int limit, CancellationToken cancellationToken = default);
}

public sealed class DormantNotePicker : IDormantNotePicker
{
    private readonly IBriefingReadRepository _briefingReadRepository;
    private readonly IAiServiceClient _aiServiceClient;
    private readonly TimeSpan _timeout;

    public DormantNotePicker(
        IBriefingReadRepository briefingReadRepository,
        IAiServiceClient aiServiceClient,
        TimeSpan? timeout = null)
    {
        _briefingReadRepository = briefingReadRepository;
        _aiServiceClient = aiServiceClient;
        _timeout = timeout ?? TimeSpan.FromSeconds(10);
    }

    public async Task<IReadOnlyList<BriefingResurfacedNote>> PickAsync(
        Guid userId, DateTime nowUtc, int limit, CancellationToken cancellationToken = default)
    {
        var dormantBefore = nowUtc - BriefingLimits.DormantAfter;
        var cooldownBefore = nowUtc - BriefingLimits.ResurfaceCooldown;
        var recentSince = nowUtc - BriefingLimits.RecentWindow;

        var anchors = await _briefingReadRepository.ListRecentAnchorIdsAsync(
            userId, recentSince, BriefingLimits.MaxRecentAnchors, cancellationToken);
        if (anchors.Count == 0)
        {
            return [];
        }

        var candidates = await _briefingReadRepository.ListDormantCandidateIdsAsync(
            userId, dormantBefore, cooldownBefore, cancellationToken);
        if (candidates.Count == 0)
        {
            return [];
        }

        IReadOnlyList<SimilarityPair> pairs;
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(_timeout);
        try
        {
            pairs = await _aiServiceClient.GetSimilarityPairsAsync(
                userId, anchors, candidates,
                RelevanceLimits.RelatedNoteSimilarityFloor,
                limit,
                cts.Token);
        }
        catch
        {
            return [];
        }

        if (pairs.Count == 0)
        {
            return [];
        }

        var candidateIds = pairs.Select(p => p.CandidateId).Distinct().ToList();
        var anchorIds = pairs.Select(p => p.AnchorId).Distinct().ToList();
        var allIds = candidateIds.Concat(anchorIds).Distinct().ToList();

        var details = await _briefingReadRepository.ListNoteDetailsByIdsAsync(userId, allIds, cancellationToken);
        var detailById = details.ToDictionary(d => d.Id);

        var results = new List<BriefingResurfacedNote>();
        foreach (var pair in pairs)
        {
            if (!detailById.TryGetValue(pair.CandidateId, out var candidate)) continue;
            if (!detailById.TryGetValue(pair.AnchorId, out var anchor)) continue;

            var dormantForDays = (int)(nowUtc - candidate.LastActivity).TotalDays;
            results.Add(new BriefingResurfacedNote(
                candidate.Id,
                candidate.Title,
                candidate.Content,
                dormantForDays,
                new BriefingNote(anchor.Id, anchor.Title, anchor.Content)));
        }

        return results;
    }
}
