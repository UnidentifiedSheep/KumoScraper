using Kumo.Abstractions.Serialization;
using Kumo.Abstractions.Storage;
using Kumo.Failures;
using Kumo.Fetching;
using Kumo.Serialization;
using Microsoft.Extensions.Logging;

namespace Kumo.Running;

internal sealed record ConsumerContext(
	IKumoStore Store,
	TypeRegistry Types,
	PageLoader Pages,
	PayloadSerializer Payloads,
	TimeProvider Time,
	TimeSpan PollInterval,
	ILoggerFactory Logging,
	FailurePolicy Failures,
	Partition Partition,
	string Pipeline,
	RequestLimits Limits,
	IReadOnlyDictionary<string, SiteOptions> Sites);
