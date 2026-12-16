using System;
using System.IO;
using McMaster.Extensions.CommandLineUtils;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using PaGetto.Core.Migration;

namespace PaGetto;

public partial class Program
{
    // Read from the environment, since other users of the machine can see a command's arguments.
    private const string ImportPasswordVariable = "PAGETTO_IMPORT_PASSWORD";
    private const string ImportTokenVariable = "PAGETTO_IMPORT_TOKEN";

    /// <summary>
    /// The <c>import artifactory</c> and <c>import nexus</c> commands.
    /// </summary>
    private static void AddRepositoryImportCommand(CommandLineApplication import, IHost host, RepositoryManager manager)
    {
        import.Command(manager.ToString().ToLowerInvariant(), command =>
        {
            command.Description = $"Copies a NuGet, npm, Maven or PyPI repository of {manager} into a feed. The server may keep running.";
            command.ExtendedHelpText = $"""

                The password is read from the environment variable {ImportPasswordVariable}; or set
                {ImportTokenVariable} to an access token and leave --username out.
                """;
            var url = command.Argument(
                "url",
                manager == RepositoryManager.Artifactory ? "The server, e.g. https://example.jfrog.io/artifactory." : "The server, e.g. https://nexus.example.com.").IsRequired();
            var repository = command.Argument("repository", "The name of the repository.").IsRequired();
            var feed = command.Option("--feed", "The slug of the feed to copy into, which must have the repository's type.", CommandOptionType.SingleValue).IsRequired();
            var username = command.Option("--username", "The account to sign in with. Without it and a token, the repository is read anonymously.", CommandOptionType.SingleValue);
            var reportFile = command.Option("--report", "A CSV file to write with what happened to each file.", CommandOptionType.SingleValue);

            command.OnExecuteAsync(async cancellationToken =>
            {
                var password = Environment.GetEnvironmentVariable(ImportPasswordVariable);
                var token = Environment.GetEnvironmentVariable(ImportTokenVariable);
                if (username.HasValue() && string.IsNullOrEmpty(password))
                {
                    await command.Error.WriteLineAsync($"Set the environment variable {ImportPasswordVariable} to the password of {username.Value()}.");
                    return 1;
                }

                Uri.TryCreate(url.Value, UriKind.Absolute, out var serverUrl);
                var options = new RepositoryImportOptions
                {
                    Manager = manager,
                    Url = serverUrl,
                    Repository = repository.Value,
                    Feed = feed.Value(),
                    Username = username.Value(),
                    Password = password,
                    Token = username.HasValue() ? null : token,
                    Actor = "command-line",
                };

                // Written as it goes, so an interrupted run has a report too.
                await using var report = reportFile.HasValue() ? new StreamWriter(reportFile.Value()) { AutoFlush = true } : null;
                report?.WriteLine("path,outcome,message");

                using var scope = host.Services.CreateScope();
                try
                {
                    var counts = await scope.ServiceProvider.GetRequiredService<RepositoryImporter>().ImportAsync(
                        options,
                        file =>
                        {
                            report?.WriteLine($"{ToCsv(file.Path)},{file.Outcome},{ToCsv(file.Message)}");
                            if (file.Outcome is ImportOutcome.Copied)
                            {
                                command.Out.WriteLine($"Copied {file.Path}");
                            }
                            else if (file.Outcome is not ImportOutcome.AlreadyThere)
                            {
                                command.Error.WriteLine($"{file.Outcome}: {file.Path}: {file.Message}");
                            }
                        },
                        cancellationToken);

                    await command.Out.WriteLineAsync(
                        $"Copied {counts[ImportOutcome.Copied]} files; {counts[ImportOutcome.AlreadyThere]} were there already, " +
                        $"{counts[ImportOutcome.Skipped]} skipped, {counts[ImportOutcome.Conflict]} in conflict, {counts[ImportOutcome.Failed]} failed.");

                    return counts[ImportOutcome.Conflict] + counts[ImportOutcome.Failed] == 0 ? 0 : 1;
                }
                catch (RepositoryImportException e)
                {
                    await command.Error.WriteLineAsync(e.Message);
                    return 1;
                }
            });
        });
    }

    private static string ToCsv(string value)
    {
        return string.IsNullOrEmpty(value) ? string.Empty : $"\"{value.Replace("\"", "\"\"", StringComparison.Ordinal)}\"";
    }
}
