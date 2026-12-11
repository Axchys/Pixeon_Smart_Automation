using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace SmartCpgApp
{
    // Um .exe só:
    //   SmartCpgApp.exe            -> abre a janela
    //   SmartCpgApp.exe --cli ...  -> roda o lançador (o mesmo do console) sem janela; a janela
    //                                 usa isso para cada etapa e mostra a saída no Registro.
    public static class Program
    {
        [STAThread]
        static int Main(string[] args)
        {
            if (args.Length > 0 && args[0] == "--cli")
            {
                var saida = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true };
                Console.SetOut(saida);
                Console.SetError(saida);
                return global::SmartCpg.Programa.Rodar(args.Skip(1).ToArray());
            }

            WinRT.ComWrappersSupport.InitializeComWrappers();
            Microsoft.UI.Xaml.Application.Start(p =>
            {
                var contexto = new Microsoft.UI.Dispatching.DispatcherQueueSynchronizationContext(
                    Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread());
                SynchronizationContext.SetSynchronizationContext(contexto);
                new App();
            });
            return 0;
        }
    }
}
