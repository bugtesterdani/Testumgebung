using Testumgebung.Contracts;
using Testumgebung.Domain.Scopes;

namespace Testumgebung.Domain.Code;

/// <summary>Laufzeitkontext für Codebibliotheken; wird nicht als Projektport gespeichert.</summary>
public static class StationCodeContext
{
    public static IReadOnlyList<CodePort> Ports(IReadOnlyList<CodePort> ports, CodeLanguage language = CodeLanguage.CSharp)
    {
        if (ports.Any(port => port.Name == Scope.StationVariable))
            throw new InvalidOperationException($"'{Scope.StationVariable}' ist eine schreibgeschützte Systemvariable und kein Portname.");
        // Externe VIs behalten ihren festen DLL-Connector unverändert.
        if (language == CodeLanguage.LabView) return ports;
        // InOut liefert den Schnappschuss zurück, damit auch direkte Zuweisungen erkannt werden.
        return [.. ports, new(Scope.StationVariable, VarType.String, PortDirection.InOut)];
    }

    public static void Verify(CodeResult result, object? expected)
    {
        if (result.Values.TryGetValue(Scope.StationVariable, out var value) && !Equals(value, expected))
            throw new InvalidOperationException($"Systemvariable '{Scope.StationVariable}' ist schreibgeschützt.");
    }
}
