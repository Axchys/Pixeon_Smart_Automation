using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace CoisasDaImagem.Models;

public abstract class Observavel : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected bool Definir<T>(ref T campo, T valor, [CallerMemberName] string? nome = null)
    {
        if (EqualityComparer<T>.Default.Equals(campo, valor)) return false;
        campo = valor;
        Avisar(nome!);
        return true;
    }

    protected void Avisar(string nome) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nome));
}
