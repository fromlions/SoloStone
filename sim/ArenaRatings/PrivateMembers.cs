using System;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;

// Members of the bot and the engine that are not public are reached with UnsafeAccessor. Such a link is looked up at its first use only, and a pilot that is trying something out takes every
// error for "this does not work here". A renamed member would then not stop a run but quietly make its players worse, so all links are made before the first game.
internal static class PrivateMembers
{
    internal static void Check()
    {
        var links = typeof(PrivateMembers).Assembly.GetTypes().SelectMany(type => type.GetMethods(BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public))
            .Where(method => method.IsDefined(typeof(UnsafeAccessorAttribute), false));
        foreach (var link in links)
            try { RuntimeHelpers.PrepareMethod(link.MethodHandle); }
            catch (Exception e) when (e is MissingMemberException || e is AmbiguousMatchException || e is BadImageFormatException)
            {
                throw new InvalidOperationException($"{link.DeclaringType.Name}.{link.Name} no longer fits the bot: {e.Message}");
            }
    }
}
