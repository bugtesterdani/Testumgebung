using Testumgebung.Domain.Code;

namespace Testumgebung.Engine;

/// <summary>A suspended code block may resume after compilation; its cached runtime view retains the run fence.</summary>
internal sealed class EmergencyCodeRuntime(ICodeRuntime inner, Action check) : ICodeRuntime
{
    public ICodeRuntime WithPythonEnvironment(string? programVenv, string? variableVenv)
    { check(); return new EmergencyCodeRuntime(inner.WithPythonEnvironment(programVenv, variableVenv), check); }
    public Task<string> GetRuntimeInfoAsync(CodeLanguage language, CancellationToken cancellationToken)
    { check(); return inner.GetRuntimeInfoAsync(language, cancellationToken); }
    public Task<CompileResult> CompileAsync(CodeRequest request, CancellationToken cancellationToken)
    { check(); return inner.CompileAsync(request, cancellationToken); }
    public Task<CodeResult> InvokeAsync(CodeRequest request, IReadOnlyDictionary<string, object?> values, ICodeHost host, TimeSpan abortTimeout, CancellationToken cancellationToken)
    { check(); return inner.InvokeAsync(request, values, host, abortTimeout, cancellationToken); }
}
