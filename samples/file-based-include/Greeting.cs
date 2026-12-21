#:property OutputType=Library
#:property TargetFramework=net10.0
#:property PublishAot=false
#:package Devo6.WorkFlow.Engine@[0.2.16-pre]

using Devo6.WorkFlow.Abstractions;
using Devo6.WorkFlow.Engine;

/// <summary>親からも単独でも使える子フローです。</summary>
[WorkflowEntry("Greeting")]
public sealed class GreetingWorkflow : IWorkflowEntryProvider
{
    /// <inheritdoc />
    public IWorkflowEntry Create() => Define();

    /// <summary>挨拶を組み立てて表示する子フローを定義します。</summary>
    /// <returns>挨拶を結果として返す子フローです。</returns>
    internal static CompositeStep<string> Define() =>
        CompositeStep.Define("Greeting")
            .Run("CreateMessage", input => input.Context.Get<GreetingSettings>().Message)
            .WithConfig<GreetingSettings>()
            .Run("ShowMessage", message =>
            {
                System.Console.WriteLine(message);
                return message;
            });
}

/// <summary>親と子が共有する実行時の設定です。</summary>
public sealed class GreetingSettings
{
    /// <summary>子フローが表示し、親へ返す挨拶を取得または設定します。</summary>
    public string Message { get; set; } = "";
}
