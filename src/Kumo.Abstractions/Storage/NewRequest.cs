using Kumo.Abstractions.Http;

namespace Kumo.Abstractions.Storage;

/// <param name="Parent">Page the request was made from.</param>
public sealed record NewRequest(Request Request, EntryRef? Parent = null);
