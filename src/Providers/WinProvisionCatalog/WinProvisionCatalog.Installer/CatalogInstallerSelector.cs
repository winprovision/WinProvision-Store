using WinProvision.Contracts.Packages;

namespace WinProvision.Providers.WinProvisionCatalog.Installer;

/// <summary>
/// Seletor puro e determinístico de instaladores do catálogo v3 (BLOCO-410, doc 42 seção 4).
/// <para>
/// Ordem de avaliação:
/// 1) Lista vazia -> <see cref="InstallerSelectionFailure.NoInstallers"/>;
/// 2) Arquitetura compatível -> <see cref="InstallerSelectionFailure.NoCompatibleArchitecture"/>;
/// 3) Escopo pedido (sem relaxar escopo) -> <see cref="InstallerSelectionFailure.NoMatchingScope"/>;
/// 4) Instalável (<c>Installable == true</c>) -> <see cref="InstallerSelectionFailure.NotInstallable"/> preservando o motivo;
/// 5) Contexto: em <c>MachineContext</c> (SYSTEM) descarta <c>scope "user"</c> e <c>"prohibited"</c> ->
///    <see cref="InstallerSelectionFailure.UnsuitableContext"/>; sem elevação (ex.: <c>FirstLogon</c>) só aceita
///    <c>"prohibited"</c>, <c>"self"</c> ou <c>scope "user"</c> não <c>"required"</c>, preferindo <c>"prohibited"</c> ->
///    <see cref="InstallerSelectionFailure.ElevationRequired"/>;
/// 6) Melhor idioma conforme <c>PreferredLocales</c>;
/// 7) Prioridade original do manifesto (<c>Index</c> menor vence).
/// </para>
/// <para>
/// Referência de compatibilidade de arquitetura e idioma: <c>microsoft/winget-cli</c> (MIT),
/// <c>src/AppInstallerCommonCore/Manifest/ManifestComparator.cpp</c> (commit <c>3cd30920bb9b603bf350f92ec8578a9be9d68543</c>)
/// e <c>src/AppInstallerCommonCore/Architecture.cpp</c>.
/// Ordem exata de arquitetura por arquitetura de sistema:
/// - <c>x64</c>: <c>x64</c> &gt; <c>neutral</c> &gt; <c>x86</c>
/// - <c>arm64</c>: <c>arm64</c> &gt; <c>neutral</c> &gt; <c>x64</c> (quando <c>AllowX64OnArm64 == true</c>) &gt; <c>x86</c> &gt; <c>arm</c>
/// - <c>x86</c>: <c>x86</c> &gt; <c>neutral</c>
/// - <c>arm</c>: <c>arm</c> &gt; <c>neutral</c>
/// </para>
/// <para>
/// Regra estrita de escopo (doc 42 seção 4 — não relaxar escopo):
/// - <see cref="PackageScope.Machine"/> aceita somente <c>scope == "machine"</c> (rejeita <c>"user"</c> e <c>null</c>);
/// - <see cref="PackageScope.User"/> aceita somente <c>scope == "user"</c> (rejeita <c>"machine"</c> e <c>null</c>);
/// - <see cref="PackageScope.Default"/> aceita qualquer escopo sem impor preferência implícita, preservando a ordem do manifesto.
/// </para>
/// </summary>
public static class CatalogInstallerSelector
{
    private enum NormalizedArchitecture
    {
        Unknown = 0,
        X64 = 1,
        X86 = 2,
        Arm64 = 3,
        Arm = 4,
        Neutral = 5
    }

    private readonly record struct LocaleRank(
        int Category,
        int PreferenceIndex,
        int SubRank,
        int ExactPreferenceIndex) : IComparable<LocaleRank>
    {
        public int CompareTo(LocaleRank other)
        {
            var cmp = Category.CompareTo(other.Category);
            if (cmp != 0)
                return cmp;

            cmp = PreferenceIndex.CompareTo(other.PreferenceIndex);
            if (cmp != 0)
                return cmp;

            cmp = SubRank.CompareTo(other.SubRank);
            if (cmp != 0)
                return cmp;

            return ExactPreferenceIndex.CompareTo(other.ExactPreferenceIndex);
        }
    }

    private readonly record struct EligibleCandidate(
        CatalogInstallerCandidate Candidate,
        int ArrayPosition,
        int ArchitectureRank,
        int ElevationRank,
        LocaleRank LocaleScore) : IComparable<EligibleCandidate>
    {
        public int CompareTo(EligibleCandidate other)
        {
            var cmp = ArchitectureRank.CompareTo(other.ArchitectureRank);
            if (cmp != 0)
                return cmp;

            cmp = ElevationRank.CompareTo(other.ElevationRank);
            if (cmp != 0)
                return cmp;

            cmp = LocaleScore.CompareTo(other.LocaleScore);
            if (cmp != 0)
                return cmp;

            cmp = Candidate.Index.CompareTo(other.Candidate.Index);
            if (cmp != 0)
                return cmp;

            return ArrayPosition.CompareTo(other.ArrayPosition);
        }
    }

    public static InstallerSelectionResult Select(
        IReadOnlyList<CatalogInstallerCandidate> installers,
        InstallerSelectionRequest request)
    {
        ArgumentNullException.ThrowIfNull(installers);
        ArgumentNullException.ThrowIfNull(request);

        if (installers.Count == 0)
        {
            return InstallerSelectionResult.Fail(
                InstallerSelectionFailure.NoInstallers,
                "Nenhum instalador disponível na versão do catálogo.");
        }

        var systemArch = NormalizeSystemArchitecture(request.SystemArchitecture);
        if (systemArch == NormalizedArchitecture.Unknown)
        {
            return InstallerSelectionResult.Fail(
                InstallerSelectionFailure.NoCompatibleArchitecture,
                $"Arquitetura do sistema desconhecida ou não suportada: '{request.SystemArchitecture}'.");
        }

        // 2. Arquitetura compatível (ManifestComparator.cpp / Architecture.cpp)
        var archMatched = new List<(CatalogInstallerCandidate Candidate, int ArrayPos, int ArchRank)>(installers.Count);
        for (var i = 0; i < installers.Count; i++)
        {
            var candidate = installers[i]
                ?? throw new ArgumentException($"O instalador na posição {i} não pode ser nulo.", nameof(installers));

            var archRank = GetArchitectureRank(systemArch, candidate.Architecture, request.AllowX64OnArm64);
            if (archRank >= 0)
                archMatched.Add((candidate, i, archRank));
        }

        if (archMatched.Count == 0)
        {
            return InstallerSelectionResult.Fail(
                InstallerSelectionFailure.NoCompatibleArchitecture,
                $"Nenhum instalador compatível com a arquitetura '{FormatArchitecture(systemArch)}'.");
        }

        // 3. Escopo pedido — não relaxar escopo (doc 42 seção 4)
        var scopeMatched = new List<(CatalogInstallerCandidate Candidate, int ArrayPos, int ArchRank)>(archMatched.Count);
        foreach (var item in archMatched)
        {
            if (MatchesRequestedScope(item.Candidate.Scope, request.RequestedScope))
                scopeMatched.Add(item);
        }

        if (scopeMatched.Count == 0)
        {
            return InstallerSelectionResult.Fail(
                InstallerSelectionFailure.NoMatchingScope,
                $"Nenhum instalador compatível com o escopo solicitado '{request.RequestedScope}'.");
        }

        // 4. Instalável (installable: true)
        var installable = new List<(CatalogInstallerCandidate Candidate, int ArrayPos, int ArchRank)>(scopeMatched.Count);
        foreach (var item in scopeMatched)
        {
            if (item.Candidate.Installable)
                installable.Add(item);
        }

        if (installable.Count == 0)
        {
            var reason = BuildNotInstallableReason(scopeMatched);
            return InstallerSelectionResult.Fail(InstallerSelectionFailure.NotInstallable, reason);
        }

        // 5. Contexto de execução: SYSTEM (MachineContext) e sem elevação (FirstLogon)
        var elevationEligible = new List<EligibleCandidate>(installable.Count);
        foreach (var item in installable)
        {
            var elevationToken = NormalizeToken(item.Candidate.Elevation);
            var scopeToken = NormalizeToken(item.Candidate.Scope);

            // Como SYSTEM, um instalador por usuário iria para o perfil do SYSTEM e pareceria sucesso.
            if (request.MachineContext && (scopeToken == "user" || elevationToken == "prohibited"))
                continue;

            // Sem elevação, só roda o que comprovadamente dispensa: o resto falharia em silêncio.
            if (!request.AllowElevation && !CanRunWithoutElevation(scopeToken, elevationToken))
                continue;

            var elevationRank = request.AllowElevation
                ? 0
                : (elevationToken == "prohibited" ? 0 : 1);

            var localeScore = ComputeLocaleRank(item.Candidate.Locale, request.PreferredLocales);
            elevationEligible.Add(new EligibleCandidate(
                item.Candidate,
                item.ArrayPos,
                item.ArchRank,
                elevationRank,
                localeScore));
        }

        if (elevationEligible.Count == 0)
        {
            if (request.MachineContext)
            {
                return InstallerSelectionResult.Fail(
                    InstallerSelectionFailure.UnsuitableContext,
                    "Os instaladores compatíveis são por usuário ou recusam elevação, e a instalação roda como SYSTEM.");
            }

            return InstallerSelectionResult.Fail(
                InstallerSelectionFailure.ElevationRequired,
                "Os instaladores compatíveis exigem ou podem exigir elevação, e o contexto atual não é elevado.");
        }

        // 6 e 7. Melhor idioma + prioridade original do manifesto (menor Index vence)
        var best = elevationEligible[0];
        for (var i = 1; i < elevationEligible.Count; i++)
        {
            if (elevationEligible[i].CompareTo(best) < 0)
                best = elevationEligible[i];
        }

        var selected = best.Candidate;
        var summary =
            $"Selecionado instalador #{selected.Index} " +
            $"(arch={NormalizeTokenOrDefault(selected.Architecture, "unknown")}, " +
            $"scope={NormalizeTokenOrDefault(selected.Scope, "unspecified")}, " +
            $"locale={NormalizeBcp47OrDefault(selected.Locale, "neutral")}, " +
            $"elevation={NormalizeTokenOrDefault(selected.Elevation, "unknown")}).";

        return InstallerSelectionResult.Success(selected, selected.Index, summary);
    }

    private static bool CanRunWithoutElevation(string scope, string elevation) =>
        elevation is "prohibited" or "self" || (scope == "user" && elevation != "required");

    private static NormalizedArchitecture NormalizeSystemArchitecture(string? value) =>
        NormalizeToken(value) switch
        {
            "x64" or "amd64" => NormalizedArchitecture.X64,
            "x86" or "i386" => NormalizedArchitecture.X86,
            "arm64" or "aarch64" => NormalizedArchitecture.Arm64,
            "arm" => NormalizedArchitecture.Arm,
            _ => NormalizedArchitecture.Unknown
        };

    private static NormalizedArchitecture NormalizeCandidateArchitecture(string? value) =>
        NormalizeToken(value) switch
        {
            "x64" or "amd64" => NormalizedArchitecture.X64,
            "x86" or "i386" => NormalizedArchitecture.X86,
            "arm64" or "aarch64" => NormalizedArchitecture.Arm64,
            "arm" => NormalizedArchitecture.Arm,
            "neutral" => NormalizedArchitecture.Neutral,
            _ => NormalizedArchitecture.Unknown
        };

    private static int GetArchitectureRank(
        NormalizedArchitecture systemArch,
        string? candidateArchRaw,
        bool allowX64OnArm64)
    {
        var candidateArch = NormalizeCandidateArchitecture(candidateArchRaw);
        if (candidateArch == NormalizedArchitecture.Unknown)
            return -1;

        return systemArch switch
        {
            NormalizedArchitecture.X64 => candidateArch switch
            {
                NormalizedArchitecture.X64 => 0,
                NormalizedArchitecture.Neutral => 1,
                NormalizedArchitecture.X86 => 2,
                _ => -1
            },
            NormalizedArchitecture.Arm64 => candidateArch switch
            {
                NormalizedArchitecture.Arm64 => 0,
                NormalizedArchitecture.Neutral => 1,
                NormalizedArchitecture.X64 => allowX64OnArm64 ? 2 : -1,
                NormalizedArchitecture.X86 => 3,
                NormalizedArchitecture.Arm => 4,
                _ => -1
            },
            NormalizedArchitecture.X86 => candidateArch switch
            {
                NormalizedArchitecture.X86 => 0,
                NormalizedArchitecture.Neutral => 1,
                _ => -1
            },
            NormalizedArchitecture.Arm => candidateArch switch
            {
                NormalizedArchitecture.Arm => 0,
                NormalizedArchitecture.Neutral => 1,
                _ => -1
            },
            _ => -1
        };
    }

    private static bool MatchesRequestedScope(string? candidateScope, PackageScope requestedScope)
    {
        var normalized = NormalizeToken(candidateScope);
        return requestedScope switch
        {
            PackageScope.Machine => normalized == "machine",
            PackageScope.User => normalized == "user",
            PackageScope.Default => true,
            _ => false
        };
    }

    private static string BuildNotInstallableReason(
        List<(CatalogInstallerCandidate Candidate, int ArrayPos, int ArchRank)> candidates)
    {
        var reasons = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var item in candidates)
        {
            var reason = item.Candidate.UninstallableReason?.Trim();
            if (!string.IsNullOrEmpty(reason) && seen.Add(reason))
                reasons.Add(reason);
        }

        return reasons.Count > 0
            ? string.Join("; ", reasons)
            : "Nenhum instalador compatível está marcado como instalável no catálogo.";
    }

    /// <summary>
    /// Ordena idiomas seguindo a ideia de <c>LocaleComparator</c> em <c>ManifestComparator.cpp</c>:
    /// preferência exata &gt; idioma base da preferência &gt; <c>null</c>/neutro &gt; fallback <c>en-US</c>/<c>en</c> &gt; outros.
    /// </summary>
    private static LocaleRank ComputeLocaleRank(string? candidateLocaleRaw, IReadOnlyList<string>? preferredLocales)
    {
        var candidate = NormalizeBcp47(candidateLocaleRaw);
        if (string.IsNullOrEmpty(candidate) || candidate.Equals("neutral", StringComparison.OrdinalIgnoreCase))
            return new LocaleRank(Category: 1, PreferenceIndex: 0, SubRank: 0, ExactPreferenceIndex: int.MaxValue);

        var candidateBase = ExtractBaseLanguage(candidate);

        if (preferredLocales is { Count: > 0 })
        {
            var exactIndex = FindExactPreferenceIndex(candidate, preferredLocales);
            for (var p = 0; p < preferredLocales.Count; p++)
            {
                var pref = NormalizeBcp47(preferredLocales[p]);
                if (string.IsNullOrEmpty(pref))
                    continue;

                if (candidate.Equals(pref, StringComparison.OrdinalIgnoreCase))
                    return new LocaleRank(Category: 0, PreferenceIndex: p, SubRank: 0, ExactPreferenceIndex: exactIndex);

                var prefBase = ExtractBaseLanguage(pref);
                if (!string.IsNullOrEmpty(prefBase) && candidateBase.Equals(prefBase, StringComparison.OrdinalIgnoreCase))
                {
                    var isBaseOnlyTag = candidate.Equals(prefBase, StringComparison.OrdinalIgnoreCase);
                    return new LocaleRank(
                        Category: 0,
                        PreferenceIndex: p,
                        SubRank: isBaseOnlyTag ? 1 : 2,
                        ExactPreferenceIndex: exactIndex);
                }
            }
        }

        if (candidate.Equals("en-US", StringComparison.OrdinalIgnoreCase))
            return new LocaleRank(Category: 2, PreferenceIndex: 0, SubRank: 0, ExactPreferenceIndex: int.MaxValue);

        if (candidate.Equals("en", StringComparison.OrdinalIgnoreCase))
            return new LocaleRank(Category: 2, PreferenceIndex: 0, SubRank: 1, ExactPreferenceIndex: int.MaxValue);

        if (candidateBase.Equals("en", StringComparison.OrdinalIgnoreCase))
            return new LocaleRank(Category: 2, PreferenceIndex: 0, SubRank: 2, ExactPreferenceIndex: int.MaxValue);

        return new LocaleRank(Category: 3, PreferenceIndex: 0, SubRank: 0, ExactPreferenceIndex: int.MaxValue);
    }

    private static int FindExactPreferenceIndex(string candidate, IReadOnlyList<string> preferredLocales)
    {
        for (var i = 0; i < preferredLocales.Count; i++)
        {
            var pref = NormalizeBcp47(preferredLocales[i]);
            if (!string.IsNullOrEmpty(pref) && candidate.Equals(pref, StringComparison.OrdinalIgnoreCase))
                return i;
        }

        return int.MaxValue;
    }

    private static string NormalizeBcp47(string? locale) =>
        string.IsNullOrWhiteSpace(locale) ? string.Empty : locale.Trim().Replace('_', '-');

    private static string ExtractBaseLanguage(string bcp47Tag)
    {
        var dashIndex = bcp47Tag.IndexOf('-');
        return dashIndex >= 0 ? bcp47Tag[..dashIndex] : bcp47Tag;
    }

    private static string NormalizeToken(string? value) =>
        string.IsNullOrWhiteSpace(value) ? string.Empty : value.Trim().ToLowerInvariant();

    private static string NormalizeTokenOrDefault(string? value, string fallback)
    {
        var normalized = NormalizeToken(value);
        return normalized.Length == 0 ? fallback : normalized;
    }

    private static string NormalizeBcp47OrDefault(string? value, string fallback)
    {
        var normalized = NormalizeBcp47(value);
        return normalized.Length == 0 ? fallback : normalized;
    }

    private static string FormatArchitecture(NormalizedArchitecture architecture) =>
        architecture switch
        {
            NormalizedArchitecture.X64 => "x64",
            NormalizedArchitecture.X86 => "x86",
            NormalizedArchitecture.Arm64 => "arm64",
            NormalizedArchitecture.Arm => "arm",
            NormalizedArchitecture.Neutral => "neutral",
            _ => "unknown"
        };
}
