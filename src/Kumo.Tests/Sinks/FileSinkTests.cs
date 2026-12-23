using Kumo.Abstractions.Processing;
using Kumo.Sinks;

namespace Kumo.Tests.Sinks;

public sealed class FileSinkTests : IDisposable
{
	private readonly string _file = Path.Combine(Path.GetTempPath(), $"kumo-file-{Guid.NewGuid():N}.txt");

	private static CancellationToken Token => TestContext.Current.CancellationToken;

	public void Dispose()
	{
		foreach (var file in Directory.GetFiles(Path.GetTempPath(), Path.GetFileName(_file) + "*"))
			File.Delete(file);
	}

	[Fact]
	public async Task Old_file_stays_whole_until_the_run_completes()
	{
		await File.WriteAllTextAsync(_file, "old\n", Token);
		using var sink = new JsonLinesSink<Row>(_file);
		var run = Guid.NewGuid();

		await sink.WriteAsync(Batch(run, new Row("a", 1)), Token);
		await sink.WriteAsync(Batch(run, new Row("b", 2)), Token);

		Assert.Equal("old\n", await File.ReadAllTextAsync(_file, Token));
		Assert.True(File.Exists(sink.PartOf(run)));

		await sink.CompleteAsync(new SinkCompletion(run), Token);

		Assert.Equal(["""{"name":"a","count":1}""", """{"name":"b","count":2}"""], await File.ReadAllLinesAsync(_file, Token));
		Assert.False(File.Exists(sink.PartOf(run)));
	}

	[Fact]
	public async Task Run_that_wrote_nothing_leaves_the_file_as_it_was()
	{
		await File.WriteAllTextAsync(_file, "old\n", Token);
		using var sink = new JsonLinesSink<Row>(_file);

		await sink.CompleteAsync(new SinkCompletion(Guid.NewGuid()), Token);

		Assert.Equal("old\n", await File.ReadAllTextAsync(_file, Token));
	}

	[Fact]
	public async Task Half_a_line_left_by_a_crash_is_dropped_before_the_run_goes_on()
	{
		var run = Guid.NewGuid();
		using var sink = new JsonLinesSink<Row>(_file);
		await File.WriteAllTextAsync(sink.PartOf(run), "{\"name\":\"a\",\"count\":1}\n{\"name\":\"b\",\"cou", Token);

		await sink.WriteAsync(Batch(run, new Row("c", 3)), Token);
		await sink.CompleteAsync(new SinkCompletion(run), Token);

		Assert.Equal(["""{"name":"a","count":1}""", """{"name":"c","count":3}"""], await File.ReadAllLinesAsync(_file, Token));
	}

	[Fact]
	public async Task Csv_has_a_header_escapes_and_invariant_values()
	{
		using var sink = new CsvSink<Wide>(_file);
		var run = Guid.NewGuid();
		var at = new DateTimeOffset(2026, 12, 23, 10, 30, 0, TimeSpan.Zero);

		await sink.WriteAsync(Batch(run, new Wide("plain", 1.5m, at, true, null, ["x", "y"])), Token);
		await sink.WriteAsync(Batch(run, new Wide("a, \"quoted\"\nline", -2m, at, false, "n", [])), Token);
		await sink.CompleteAsync(new SinkCompletion(run), Token);

		Assert.Equal(
			"Text,Price,At,Ok,Note,Tags\r\n" +
			"plain,1.5,2026-12-23T10:30:00.0000000+00:00,true,,\"[\"\"x\"\",\"\"y\"\"]\"\r\n" +
			"\"a, \"\"quoted\"\"\nline\",-2,2026-12-23T10:30:00.0000000+00:00,false,n,[]\r\n",
			await File.ReadAllTextAsync(_file, Token));
	}

	[Fact]
	public async Task Files_have_no_byte_order_mark()
	{
		var run = Guid.NewGuid();
		using var lines = new JsonLinesSink<Row>(_file);
		await lines.WriteAsync(Batch(run, new Row("ü", 1)), Token);
		await lines.CompleteAsync(new SinkCompletion(run), Token);
		var jsonl = await File.ReadAllBytesAsync(_file, Token);

		using var csv = new CsvSink<Row>(_file);
		await csv.WriteAsync(Batch(run, new Row("ü", 1)), Token);
		await csv.CompleteAsync(new SinkCompletion(run), Token);

		Assert.Equal((byte)'{', jsonl[0]);
		Assert.Equal((byte)'N', (await File.ReadAllBytesAsync(_file, Token))[0]);
	}

	private static IReadOnlyList<SinkItem<T>> Batch<T>(Guid run, params T[] items)
		=> [.. items.Select((item, i) => new SinkItem<T>(item, new ItemOrigin(run, "rows", i + 1)))];

	public sealed record Row(string Name, int Count);

	public sealed record Wide(string Text, decimal Price, DateTimeOffset At, bool Ok, string? Note, string[] Tags);
}
