namespace WinProvision.Providers.Provisioning.Unattend;

/// <summary>Um problema encontrado no plano. <see cref="Code"/> é estável e serve de chave para a interface.</summary>
public sealed record UnattendIssue(string Code, string Message)
{
    public override string ToString() => $"{Code}: {Message}";
}

public sealed record UnattendValidationResult(IReadOnlyList<UnattendIssue> Errors, IReadOnlyList<UnattendIssue> Warnings)
{
    public static UnattendValidationResult Empty { get; } = new([], []);

    public bool IsValid => Errors.Count == 0;
}
