using OrientPyx.BusinessLogic.Models.Mop;

namespace OrientPyx.BusinessLogic.Interfaces;

/// <summary>
/// Sends one MOP document to a MOP server (MeOS's «Resultat online» POST, <c>DataAccess/Online/MopUploader</c>) and reads
/// its <c>&lt;MOPStatus status="…"/&gt;</c>. A transport failure or an HTTP error without a MOP answer throws a classified
/// <see cref="Models.PublishException"/>; a cancellation asked through the token stays an
/// <see cref="OperationCanceledException"/>.
/// </summary>
public interface IMopUploader
{
    Task<MopUploadAnswer> PostAsync(MopUploadRequest request, CancellationToken cancellationToken = default);
}
