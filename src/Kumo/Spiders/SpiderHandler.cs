using System.Reflection;

namespace Kumo.Spiders;

internal sealed record SpiderHandler(string Name, Type PageType, MethodInfo Method, bool IsAsync);
