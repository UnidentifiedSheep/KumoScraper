using Kumo.Abstractions.Serialization;
using Kumo.Abstractions.Storage;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Kumo.Running;

/// <summary>What every run of the process shares.</summary>
internal sealed class RunServices(
	IServiceProvider services,
	IKumoStore store,
	IRawStore raw,
	TypeRegistry types,
	KumoOptions options,
	TimeProvider time,
	ILoggerFactory? logging = null)
{
	public IServiceProvider Services { get; } = services;

	public IKumoStore Store { get; } = store;

	public IRawStore Raw { get; } = raw;

	public TypeRegistry Types { get; } = types;

	public KumoOptions Options { get; } = options;

	public TimeProvider Time { get; } = time;

	public ILoggerFactory Logging { get; } = logging ?? NullLoggerFactory.Instance;
}
