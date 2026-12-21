#:property OutputType=Library
#:property TargetFramework=net10.0
#:property PublishAot=false
#:package Devo6.WorkFlow.Engine@[0.1.0]
#:include Greeting.cs

using Devo6.WorkFlow.Abstractions;
using Devo6.WorkFlow.Engine;

[WorkflowEntry("Main")]
public sealed class MainWorkflow : IWorkflowEntryProvider
{
    public IWorkflowEntry Create() =>
        CompositeStep.Define("Main").Run<GreetingStep, string>();
}

/// <summary>別ファイルのメソッドを呼んで挨拶を表示するステップです。</summary>
public sealed class GreetingStep : IStep<string>
{
    /// <inheritdoc />
    public string Execute(StepInput input)
    {
        string message = Greeting.CreateMessage("file-based workflow");
        System.Console.WriteLine(message);
        return message;
    }
}
