using System;
using System.Threading.Tasks;

namespace LeitorEPUB.Services;

/// <summary>
/// Mantém o livro atual e troca de sessão apenas quando o novo EPUB carrega
/// com sucesso. Assim, um arquivo inválido não fecha o livro que já está aberto.
/// </summary>
public sealed class BookSession
{
    public EpubService Current { get; private set; } = new();

    public bool TryOpen(string path, out string? error)
    {
        var (candidate, loadError) = LoadCandidate(path);
        error = loadError;

        if (candidate == null)
            return false;

        Current = candidate;
        return true;
    }

    /// <summary>
    /// Carrega o EPUB fora da thread da interface para não congelar a janela
    /// em arquivos grandes. A troca da sessão acontece só no fim, na UI.
    /// </summary>
    public async Task<(bool Success, string? Error)> TryOpenAsync(string path)
    {
        var (candidate, error) = await Task.Run(() => LoadCandidate(path));

        if (candidate == null)
            return (false, error);

        Current = candidate;
        return (true, null);
    }

    private static (EpubService? Candidate, string? Error) LoadCandidate(string path)
    {
        try
        {
            var candidate = new EpubService();
            if (!candidate.LoadBook(path))
                return (null, candidate.LastError);

            return (candidate, null);
        }
        catch (Exception ex)
        {
            return (null, ex.Message);
        }
    }
}
