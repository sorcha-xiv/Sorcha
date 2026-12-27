using System.Diagnostics;
using System.Reflection;
using System.Text.RegularExpressions;

namespace Sorcha;

// An error as a log line or a problem report names it: its type and the Sorcha method it came through ("IOException in
// RecipeStore.WriteAtomic"). For a catch that covers many steps, where the type alone does not say which one failed. The
// error's message stays out, since it can hold a path.
internal static partial class ErrorPlace
{
    public static string Of(Exception exception)
    {
        // The innermost error says what went wrong; a call into another plugin has its Sorcha method only in the outer one.
        var chain = new List<Exception>();
        for (var error = exception; error is not null; error = error.InnerException)
            chain.Insert(0, error);
        var method = chain.SelectMany(error => new StackTrace(error, false).GetFrames())
            .Select(frame => frame.GetMethod())
            .FirstOrDefault(method => method?.DeclaringType?.Assembly == typeof(ErrorPlace).Assembly);
        var name = chain[0].GetType().Name;
        return method is null ? name : $"{name} in {MethodName(method)}";
    }

    // The compiler puts lambdas and async methods in types of its own, whose names hold the written method's in <>.
    private static string MethodName(MethodBase method)
    {
        var type = method.DeclaringType!;
        var name = method.Name == "MoveNext" ? type.Name : method.Name;
        while (type.Name.StartsWith('<') && type.DeclaringType is { } outer)
            type = outer;
        return $"{type.Name}.{(WrittenName().Match(name) is { Success: true } written ? written.Groups[1].Value : name)}";
    }

    [GeneratedRegex(@"<([\w.]+)>", RegexOptions.CultureInvariant)]
    private static partial Regex WrittenName();

#if DEBUG
    public static void SelfCheck()
    {
        const string here = $"{nameof(ErrorPlace)}.{nameof(SelfCheck)}";
        var thrown = Caught(() => throw new InvalidDataException(@"C:\Users\Some One"));
        var later = Caught(() => Task.Run(async () =>
        {
            await Task.Yield();
            throw new InvalidDataException();
        }).Wait());
        if (Of(thrown) != $"InvalidDataException in {here}" || Of(later) != $"InvalidDataException in {here}"
            || Of(new TargetInvocationException(thrown)) != $"InvalidDataException in {here}"
            || Of(Caught(() => int.Parse("x"))) != $"FormatException in {here}" || Of(new IOException()) != "IOException")
            throw new InvalidOperationException("An error must be named by its innermost type and the Sorcha method it came through, without its message.");

        static Exception Caught(Action action)
        {
            try
            {
                action();
            }
            catch (Exception exception)
            {
                return exception;
            }
            throw new InvalidOperationException("The action did not fail.");
        }
    }
#endif
}
