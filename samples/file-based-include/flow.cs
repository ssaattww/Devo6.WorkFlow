#:property OutputType=Library
#:property TargetFramework=net10.0
#:property PublishAot=false
#:package Devo6.WorkFlow.Engine@[0.2.16-pre]
#:include Greeting.cs

using Devo6.WorkFlow.Abstractions;
using Devo6.WorkFlow.Engine;

/// <summary>子フローの結果を受け取る親フローです。</summary>
[WorkflowEntry("Main")]
public sealed class MainWorkflow : IWorkflowEntryProvider
{
    /// <inheritdoc />
    public IWorkflowEntry Create()
    {
        CompositeStep<string> greeting = GreetingWorkflow.Define();
        return CompositeStep.Define("Main")
            .RunAsync("RunGreeting", greeting.ExecuteAsync)
            .WithConfig<GreetingSettings>()
            .Run("ShowResult", message =>
            {
                System.Console.WriteLine($"Main received: {message}");
                return message;
            });
    }
}
