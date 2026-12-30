using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;

namespace ABiasMaterials
{
    public partial class App : Application
    {
        protected override void OnStartup(StartupEventArgs args)
        {
            base.OnStartup(args);
            if (args.Args.Length == 5 && args.Args[0] == "--import-dataset")
            {
                ImportBatch(args.Args);
                return;
            }

            MainWindow = new MainWindow();
            MainWindow.Show();
        }

        private void ImportBatch(string[] args)
        {
            string report;
            int exitCode;
            try
            {
                var request = new ImportRequest(ImportMode.Dataset, args[1], args[2], Array.Empty<string>(), args[3]);
                var outcome = MaterialImporter.Import(request);
                exitCode = outcome.Issues.Count == 0 ? 0 : 1;
                report = exitCode == 0
                    ? outcome.DirectoryPath
                    : string.Join(Environment.NewLine, outcome.Issues.Select(issue => issue.ToString()));
            }
            catch (Exception error) when (MaterialImporter.IsFileError(error))
            {
                exitCode = 1;
                report = error.Message;
            }
            try
            {
                File.WriteAllText(args[4], report, new UTF8Encoding(false));
                Shutdown(exitCode);
            }
            catch (Exception error) when (MaterialImporter.IsFileError(error))
            {
                Shutdown(2);
            }
        }
    }
}
