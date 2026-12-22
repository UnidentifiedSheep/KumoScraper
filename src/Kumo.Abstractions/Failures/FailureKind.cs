namespace Kumo.Abstractions.Failures;

public enum FailureKind
{
	/// <summary>A step failed on a journal entry.</summary>
	Entry,

	/// <summary>A fetch attempt failed outside HTTP: storage, a verdict handler.</summary>
	Request,

	/// <summary>Reading a journal or a queue failed.</summary>
	Read,
}
