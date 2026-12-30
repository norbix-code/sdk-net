using System.Net.Http.Headers;
using Norbix.Sdk.Transport;
using Norbix.Sdk.Types.Hub;

namespace Norbix.Sdk;

public sealed partial class NorbixHubClient
{
    private static readonly string[] CaseIdPathParam = { "CaseId" };

    /// <summary>
    /// Adds one screenshot to a support case
    /// (POST /{version}/support/cases/{CaseId}/attachments, sent as
    /// <c>multipart/form-data</c> with one file part). PNG or JPEG only, checked by
    /// the file's first bytes; at most 5 MB per picture, 5 per message (the case's
    /// opening counts as one) and 25 per case. Norbix re-encodes the picture and
    /// drops its metadata. Answers the new attachment's id (<c>supf_…</c>). List them with
    /// <c>Support.GetSupportCaseAttachmentsAsync</c>, read one with
    /// <c>Support.DownloadSupportCaseAttachmentAsync</c>.
    /// </summary>
    /// <param name="caseId">The support case.</param>
    /// <param name="content">The file's bytes.</param>
    /// <param name="fileName">The name shown on the case (<c>screen.png</c>); Norbix sets the extension from the bytes.</param>
    /// <param name="contentType">For example <c>image/png</c>; <c>application/octet-stream</c> when left out.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    public Task<IdResponse?> AddSupportCaseAttachmentAsync(
        string caseId,
        byte[] content,
        string fileName,
        string? contentType = null,
        CancellationToken cancellationToken = default) =>
        AddSupportCaseAttachmentAsync(caseId, content, fileName, contentType, messageId: null, cancellationToken);

    /// <summary>
    /// Adds one screenshot to one of your messages on a support case (the same
    /// route; <paramref name="messageId"/> is the id <c>Support.AppendSupportCaseMessageAsync</c>
    /// answered). Without a message id the picture goes with the case itself.
    /// </summary>
    /// <param name="caseId">The support case.</param>
    /// <param name="content">The picture's bytes (PNG or JPEG).</param>
    /// <param name="fileName">The name shown on the case.</param>
    /// <param name="contentType">For example <c>image/png</c>.</param>
    /// <param name="messageId">Your message the picture belongs to, or null.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    public Task<IdResponse?> AddSupportCaseAttachmentAsync(
        string caseId,
        byte[] content,
        string fileName,
        string? contentType,
        string? messageId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(caseId);
        ArgumentNullException.ThrowIfNull(content);
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);

        var file = new ByteArrayContent(content);
        file.Headers.ContentType = MediaTypeHeaderValue.Parse(
            string.IsNullOrWhiteSpace(contentType) ? "application/octet-stream" : contentType);
        var form = new MultipartFormDataContent { { file, "file", fileName } };
        if (!string.IsNullOrWhiteSpace(messageId))
        {
            form.Add(new StringContent(messageId.Trim()), "messageId");
        }

        return Transport.SendAsync<IdResponse>(
            new NorbixRequestSpec
            {
                Target = NorbixTarget.Hub,
                Path = "/{version}/support/cases/{CaseId}/attachments",
                Method = "POST",
                Request = new AddSupportCaseAttachmentRequest { CaseId = caseId },
                PathParams = CaseIdPathParam,
                Scope = NorbixScope.Project,
                Content = form,
            },
            cancellationToken);
    }
}
