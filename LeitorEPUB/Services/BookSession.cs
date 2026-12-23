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

    /// <summary>
    /// Chave traduzível do último erro de abertura, quando houver (por
    /// exemplo, "open_drm_error"). Fica vazia para erros genéricos.
    /// </summary>
    public string LastErrorKey { get; private set; } = string.Empty;

    public bool TryOpen(string path, out string? error)
    {
        var (candidate, loadError, errorKey) = LoadCandidate(path);
        error = loadError;
        LastErrorKey = errorKey;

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
        var (candidate, error, errorKey) = await Task.Run(() => LoadCandidate(path));
        LastErrorKey = errorKey;

        if (candidate == null)
            return (false, error);

        Current = candidate;
        return (true, null);
    }

    private static (EpubService? Candidate, string? Error, string ErrorKey) LoadCandidate(string path)
    {
        try
        {
            var candidate = new EpubService();
            if (!candidate.LoadBook(path))
                return (null, candidate.LastError, candidate.LastErrorKey);

            return (candidate, null, string.Empty);
        }
        catch (Exception ex)
        {
            return (null, ex.Message, string.Empty);
        }
    }
}
