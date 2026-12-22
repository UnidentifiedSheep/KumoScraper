using System.Collections.Concurrent;
using Kumo.Rotation;
using Microsoft.Extensions.Time.Testing;

namespace Kumo.Tests.Rotation;

public sealed class RotationTests
{
	private readonly FakeTimeProvider _time = new();

	[Fact]
	public async Task Items_come_by_turns_even_from_many_threads()
	{
		var rotation = new Letters(_time, "a", "b", "c");
		var taken = new ConcurrentBag<string>();

		await Task.WhenAll(Enumerable.Range(0, 300).Select(_ => Task.Run(() => taken.Add(rotation.Take()), TestContext.Current.CancellationToken)));

		Assert.All(taken.GroupBy(t => t), g => Assert.Equal(100, g.Count()));
	}

	[Fact]
	public void Rested_item_is_skipped_until_its_rest_is_over()
	{
		var rotation = new Letters(_time, "a", "b");
		rotation.Rest("a", TimeSpan.FromMinutes(1));

		Assert.Equal(["b", "b", "b"], [rotation.Take(), rotation.Take(), rotation.Take()]);
		_time.Advance(TimeSpan.FromMinutes(1));
		Assert.Contains("a", new[] { rotation.Take(), rotation.Take() });
	}

	[Fact]
	public void When_all_rest_the_one_back_soonest_is_given()
	{
		var rotation = new Letters(_time, "a", "b");
		rotation.Rest("a", TimeSpan.FromMinutes(5));
		rotation.Rest("b", TimeSpan.FromMinutes(1));

		Assert.Equal("b", rotation.Take());
	}

	[Fact]
	public void A_new_list_forgets_who_rested()
	{
		var rotation = new Letters(_time, "a");
		rotation.Rest("a", TimeSpan.FromHours(1));
		rotation.Load("a", "b");

		Assert.Equal(2, rotation.Count);
		Assert.Equal(["a", "b"], new[] { rotation.Take(), rotation.Take() }.Order());
	}

	[Fact]
	public void Empty_rotation_explains_itself()
	{
		Assert.Throws<InvalidOperationException>(() => new Letters(_time).Take());
		Assert.Throws<ArgumentException>(() => new Letters(_time).Load());
	}

	private sealed class Letters : Rotation<string>
	{
		public Letters(TimeProvider time, params string[] items)
			: base(time)
		{
			if (items.Length > 0)
				Load(items);
		}

		public void Load(params string[] items) => Replace(items);

		public string Take() => Next();

		public new void Rest(string item, TimeSpan duration) => base.Rest(item, duration);
	}
}
