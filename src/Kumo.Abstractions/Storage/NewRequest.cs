using Kumo.Abstractions.Http;

namespace Kumo.Abstractions.Storage;

public sealed record NewRequest(Request Request, EntryRef? Parent = null);
