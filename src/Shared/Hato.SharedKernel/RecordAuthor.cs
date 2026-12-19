namespace Hato.SharedKernel;

/// <summary>
/// Who recorded an event, as the server knows it (Art. 4, ADR-0045). Built only from the
/// authenticated session: whatever author a client sends in a request or in a sync
/// payload is ignored, because an immutable history whose author can be typed by the
/// caller proves nothing.
/// </summary>
public sealed record RecordAuthor(Guid UserId, string Label)
{
    /// <summary>Matches the narrowest <c>recorded_by</c> column.</summary>
    private const int MaxLabelLength = 100;

    public static RecordAuthor From(ICurrentUser currentUser)
    {
        if (!currentUser.IsAuthenticated || currentUser.UserId is not { } userId)
            throw new UnauthorizedAccessException("Registrar un evento requiere un usuario autenticado.");

        var label = new[] { currentUser.FullName, currentUser.UserEmail, userId.ToString() }
            .First(candidate => !string.IsNullOrWhiteSpace(candidate))!
            .Trim();

        return new RecordAuthor(userId, label.Length <= MaxLabelLength ? label : label[..MaxLabelLength]);
    }
}
