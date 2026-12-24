using Kumo.Abstractions.Http;

namespace Kumo.Abstractions.Storage;

/// <param name="Depth">Taken after the priority, deepest first; 0 when the site's queue is first in, first out.</param>
public sealed record NewRequest(Request Request, EntryRef? Parent = null, int Depth = 0);
