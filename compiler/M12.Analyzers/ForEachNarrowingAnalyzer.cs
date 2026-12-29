using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace M12.Analyzers;

/// <summary>
/// M12001: `foreach (int x in someNints)`. C# converts a foreach's element to
/// the loop variable with an EXPLICIT conversion (C# spec, the foreach
/// statement), so a narrowing numeric one - nint/long/ulong to int, int to
/// byte, double to int ... - compiles without a word and cuts the value. In
/// a 64-bit kernel that is an address losing its top half. Write the loop
/// variable with the element's type and narrow it in the body with a cast
/// you can see.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class ForEachNarrowingAnalyzer : DiagnosticAnalyzer
{
    public const string Id = "M12001";

    private static readonly DiagnosticDescriptor Rule = new(
        Id,
        "foreach narrows its element",
        "foreach converts each {0} to {1} with an explicit conversion that can cut the value; write 'foreach ({0} ...)' and cast in the body",
        "Magnos",
        DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "C# converts a foreach element to the loop variable's type with an explicit conversion; a narrowing numeric one cuts values silently.");

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => ImmutableArray.Create(Rule);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterSyntaxNodeAction(Check, SyntaxKind.ForEachStatement);
    }

    private static void Check(SyntaxNodeAnalysisContext ctx)
    {
        var stmt = (ForEachStatementSyntax)ctx.Node;
        if (stmt.Type.IsVar)
            return;
        ForEachStatementInfo info = ctx.SemanticModel.GetForEachStatementInfo(stmt);
        Conversion c = info.ElementConversion;
        if (!c.Exists || !c.IsExplicit || !c.IsNumeric)
            return;
        ITypeSymbol? from = info.ElementType;
        ITypeSymbol? to = ctx.SemanticModel.GetTypeInfo(stmt.Type).Type;
        if (from == null || to == null)
            return;
        ctx.ReportDiagnostic(Diagnostic.Create(Rule, stmt.Type.GetLocation(),
            from.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat),
            to.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)));
    }
}
