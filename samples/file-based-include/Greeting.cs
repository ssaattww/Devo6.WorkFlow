/// <summary>挨拶の文面を組み立てます。</summary>
internal static class Greeting
{
    /// <summary>指定された相手への挨拶を返します。</summary>
    /// <param name="recipient">挨拶する相手です。</param>
    /// <returns>挨拶の文面です。</returns>
    internal static string CreateMessage(string recipient) => $"hello from {recipient}";
}
