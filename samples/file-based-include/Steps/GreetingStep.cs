using Devo6.WorkFlow.Abstractions;

public sealed class GreetingStep : IStep<string>
{
    public string Execute(StepInput input)
    {
        System.Console.WriteLine("hello from file-based workflow");
        return "hello";
    }
}

