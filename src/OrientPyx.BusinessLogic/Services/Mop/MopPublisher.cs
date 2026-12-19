using OrientPyx.BusinessLogic.Interfaces;
using OrientPyx.BusinessLogic.Models;
using OrientPyx.BusinessLogic.Models.Mop;

namespace OrientPyx.BusinessLogic.Services.Mop;

/// <summary>Where a MOP output sends: the server's URL, the competition id and password it gave, and whether a large
/// body may go zipped.</summary>
public sealed record MopTarget(string Url, string CompetitionId, string? Password, bool Compress = true);

/// <summary>
/// One publish: whether anything was sent, whole or as changes, how many top-level elements in how many POSTs, and
/// whether the server refused a zipped body (<c>NOZIP</c>) — the publisher then sends uncompressed for the rest of its run,
/// and the page may switch its «Стискати» off. <see cref="Competitors"/> / <see cref="Teams"/> count the whole document
/// of the day (what the server holds once this publish went through), for the page's status line.
/// </summary>
public sealed record MopPublishResult(
    bool Sent, bool Complete, int Elements, int Posts, bool ZipRejected, int Competitors = 0, int Teams = 0);

/// <summary>
/// One MOP output's sending: each call builds the day's document from the session's competition
/// (<see cref="ICompetitionEditorService.GetMopExportDataAsync"/> + <see cref="MopBuilder"/>), takes what the server does
/// not have yet (<see cref="MopDiffer"/>) and posts it in parts of 64 elements, every part zipped or plain as the first
/// one went (MeOS decides once per send). The changes count as delivered only when
/// every part was answered OK; otherwise the next call sends them again. <c>BADCMP</c> also makes the next call send
/// everything; <c>NOZIP</c> turns compression off and posts the same part again at once. A refusal throws
/// <see cref="MopServerException"/>, a transport failure <see cref="PublishException"/> — what an <c>OutputRunner</c>
/// tick reports. One instance per run (it remembers what the server has); another day or competition starts over.
/// </summary>
public sealed class MopPublisher(ICompetitionEditorService editor, IMopUploader uploader)
{
    private readonly MopDiffer _differ = new();
    private readonly SemaphoreSlim _gate = new(1, 1);
    private bool _zipRejected;
    private Guid _sentFor;

    /// <summary>«Надіслати все заново»: the next call sends the whole document.</summary>
    public void SendAllAgain() => _differ.Reset();

    public async Task<MopPublishResult> PublishAsync(
        MopTarget target, Guid dayId, MopOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(options);
        await _gate.WaitAsync(cancellationToken);
        try
        {
            // Another day (of this or another competition) is another document on the server: start it whole.
            if (dayId != _sentFor)
            {
                _differ.Reset();
                _sentFor = dayId;
            }

            var data = await editor.GetMopExportDataAsync(dayId, options.PreviousDays, cancellationToken);
            var built = MopBuilder.Build(data, options);
            var package = _differ.Prepare(built);
            if (package.IsEmpty)
                return new MopPublishResult(false, false, 0, 0, _zipRejected, built.Competitors.Count, built.Teams.Count);

            var documents = package.Documents();
            bool? zipped = null; // the first part decides; MeOS sends every part of a send the same way
            foreach (var document in documents)
                zipped = await PostAsync(target, document, zipped, cancellationToken);
            _differ.Commit(package);
            return new MopPublishResult(true, package.Complete, package.Elements.Count, documents.Count, _zipRejected,
                built.Competitors.Count, built.Teams.Count);
        }
        finally
        {
            _gate.Release();
        }
    }

    // One part — zipped as the send's first part went (null = this is the first part: by its size); NOZIP sends it again
    // uncompressed (and keeps compression off), any other refusal throws. Returns whether the part went zipped.
    private async Task<bool> PostAsync(MopTarget target, string document, bool? zipped, CancellationToken cancellationToken)
    {
        var request = new MopUploadRequest(target.Url, target.CompetitionId, target.Password, document,
            target.Compress && !_zipRejected && zipped != false) { ForceZip = zipped == true };
        var answer = await uploader.PostAsync(request, cancellationToken);
        if (answer.Status == MopServerStatus.NoZip && answer.Compressed)
        {
            _zipRejected = true;
            answer = await uploader.PostAsync(request with { Compress = false, ForceZip = false }, cancellationToken);
        }
        switch (answer.Status)
        {
            case MopServerStatus.Ok:
                return answer.Compressed;
            case MopServerStatus.BadCompetition:
                _differ.Reset(); // the server may have dropped what it had: once the id is right, send everything
                break;
        }
        throw new MopServerException(answer.Status, answer.Text);
    }
}
