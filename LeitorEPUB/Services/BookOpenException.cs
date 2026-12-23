using System;

namespace LeitorEPUB.Services;

/// <summary>
/// Falha ao abrir um livro que tem uma mensagem própria para o usuário.
/// O código da mensagem permite à interface mostrar um texto traduzido
/// (por exemplo, para livros protegidos por DRM) em vez do erro genérico.
/// </summary>
public sealed class BookOpenException : Exception
{
    public string MessageKey { get; }

    public BookOpenException(string messageKey, string message)
        : base(message)
    {
        MessageKey = messageKey;
    }
}
