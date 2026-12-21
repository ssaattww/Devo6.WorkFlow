#:property OutputType=Library
#:property TargetFramework=net10.0
#:property PublishAot=false
#:package Devo6.WorkFlow.Engine@[0.1.0]
#:include Steps/GreetingStep.cs

using Devo6.WorkFlow.Abstractions;
using Devo6.WorkFlow.Engine;

[WorkflowEntry("Main")]
public sealed class MainWorkflow : IWorkflowEntryProvider
{
    public IWorkflowEntry Create() =>
        CompositeStep.Define("Main").Run<GreetingStep, string>();
}
