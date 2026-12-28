using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using VhdAttach.Automation;

namespace VhdStudio.Automation {
    internal static class Program {
        internal const long DefaultMaxSize = 100L * 1024 * 1024 * 1024;
        private const int MaxInputCharacters = 64 * 1024;
        internal static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions(JsonSerializerDefaults.Web);

        public static async Task<int> Main(string[] args) {
            Console.InputEncoding = new UTF8Encoding(false);
            Console.OutputEncoding = new UTF8Encoding(false);
            var mcpRequested = args.Contains("--mcp", StringComparer.Ordinal);
            try {
                var options = Options.Parse(args);
                if (options.Help) {
                    Console.WriteLine(HelpText);
                    return 0;
                }
                if (options.Operation == "capabilities") {
                    Console.WriteLine(JsonSerializer.Serialize(new {
                        success = true,
                        operation = "capabilities",
                        data = new {
                            operations = new[] { "image_list", "image_inspect", "image_create", "image_attach", "image_detach",
                                "image_backup", "image_compact", "image_resize", "image_convert", "operation_status", "operation_pending", "operation_reconcile" },
                            cliOnly = new[] { "operation_reconcile" },
                            formats = new[] { "vhdx" },
                            conversionOutputs = new[] { "vhdx", "vhd" },
                            maintenanceDefaultsToDryRun = true,
                            maintenanceRequiresAdditionalGrant = true,
                            mcpTransport = "stdio",
                            mutationsRequireAllowWrite = true,
                            defaultMaxSizeBytes = DefaultMaxSize,
                        },
                    }, JsonOptions));
                    return 0;
                }
                if (options.Root == null) { throw new ArgumentException("--root must name an existing local image directory."); }
                using var operations = new AutomationOperations(options.Root, options.MaxSizeBytes, options.AllowWrite,
                    options.AllowMaintenance, options.BackupRoot, options.AllowSameDiskBackup, options.ConfirmRecovery);
                if (options.Mcp) {
                    var builder = Host.CreateApplicationBuilder(Array.Empty<string>());
                    builder.Logging.ClearProviders();
                    builder.Logging.AddConsole(console => console.LogToStandardErrorThreshold = LogLevel.Trace);
                    builder.Logging.SetMinimumLevel(LogLevel.Warning);
                    builder.Services.AddMcpServer()
                        .WithStdioServerTransport()
                        .WithTools(new DiskTools(operations), JsonOptions);
                    await builder.Build().RunAsync();
                    return 0;
                }
                if (options.Operation == null) { throw new ArgumentException("Choose an operation, --mcp, --help or capabilities."); }
                using var input = options.InputFile != null
                    ? File.OpenText(options.InputFile)
                    : Console.IsInputRedirected ? Console.In : new StringReader("{}");
                using var document = JsonDocument.Parse(ReadBounded(input), new JsonDocumentOptions { MaxDepth = 16 });
                if (document.RootElement.ValueKind != JsonValueKind.Object) { throw new ArgumentException("Operation input must be a JSON object."); }
                using var cancellation = new CancellationTokenSource();
                void Cancel(object sender, ConsoleCancelEventArgs e) {
                    // Never let Ctrl+C tear down a native resize in progress.
                    e.Cancel = true;
                    cancellation.Cancel();
                }
                Console.CancelKeyPress += Cancel;
                AutomationResult result;
                try {
                    result = operations.Execute(options.Operation, document.RootElement,
                        options.Progress ? p => Console.Error.WriteLine(JsonSerializer.Serialize(p, JsonOptions)) : null, cancellation.Token);
                } finally { Console.CancelKeyPress -= Cancel; }
                Console.WriteLine(JsonSerializer.Serialize(result, JsonOptions));
                return result.Success ? 0 : result.Error?.Code == "invalid_argument" ? 2 : 1;
            } catch (Exception error) {
                var json = JsonSerializer.Serialize(new {
                    success = false,
                    operation = "startup",
                    error = new { code = "invalid_argument", message = error.Message },
                }, JsonOptions);
                // stdout belongs exclusively to the SDK transport while serving MCP.
                (mcpRequested ? Console.Error : Console.Out).WriteLine(json);
                return 2;
            }
        }

        private static string ReadBounded(TextReader input) {
            var buffer = new char[MaxInputCharacters + 1];
            var length = 0;
            while (length < buffer.Length) {
                var read = input.Read(buffer, length, buffer.Length - length);
                if (read == 0) { break; }
                length += read;
            }
            var json = new string(buffer, 0, length);
            if (length > MaxInputCharacters || Encoding.UTF8.GetByteCount(json) > MaxInputCharacters) {
                throw new ArgumentException("JSON input exceeds 64 KiB of UTF-8 text.");
            }
            return string.IsNullOrWhiteSpace(json) ? "{}" : json;
        }

        private sealed class Options {
            internal string Root;
            internal string Operation;
            internal string InputFile;
            internal string BackupRoot;
            internal string ConfirmRecovery;
            internal long MaxSizeBytes = DefaultMaxSize;
            internal bool AllowWrite;
            internal bool AllowMaintenance;
            internal bool AllowSameDiskBackup;
            internal bool Progress;
            internal bool Mcp;
            internal bool Help;

            internal static Options Parse(string[] args) {
                var result = new Options();
                var seen = new System.Collections.Generic.HashSet<string>(StringComparer.Ordinal);
                for (var i = 0; i < args.Length; i++) {
                    var arg = args[i];
                    if (arg.StartsWith("--", StringComparison.Ordinal) && !seen.Add(arg)) { throw new ArgumentException("Repeated option: " + arg); }
                    switch (arg) {
                        case "--help": case "-h": result.Help = true; break;
                        case "--mcp": result.Mcp = true; break;
                        case "--allow-write": result.AllowWrite = true; break;
                        case "--allow-maintenance": result.AllowMaintenance = true; break;
                        case "--allow-same-disk-backup": result.AllowSameDiskBackup = true; break;
                        case "--backup-root": result.BackupRoot = Value(args, ref i); break;
                        case "--confirm-recovery": result.ConfirmRecovery = Value(args, ref i); break;
                        case "--progress": result.Progress = true; break;
                        case "--root": result.Root = Value(args, ref i); break;
                        case "--input": result.InputFile = Value(args, ref i); break;
                        case "--max-size-bytes":
                            if (!long.TryParse(Value(args, ref i), NumberStyles.None, CultureInfo.InvariantCulture, out result.MaxSizeBytes)) {
                                throw new ArgumentException("--max-size-bytes must be a positive integer.");
                            }
                            break;
                        default:
                            if (arg.StartsWith("-", StringComparison.Ordinal) || result.Operation != null) { throw new ArgumentException("Unexpected argument: " + arg); }
                            result.Operation = arg;
                            break;
                    }
                }
                if (result.Mcp && (result.Operation != null || result.InputFile != null)) { throw new ArgumentException("--mcp cannot be combined with a CLI operation or --input."); }
                if (result.Mcp && result.Progress) { throw new ArgumentException("MCP uses progress tokens. Use --progress only with the CLI."); }
                if (result.ConfirmRecovery != null && result.Operation != "operation_reconcile") {
                    throw new ArgumentException("--confirm-recovery applies only to the CLI operation_reconcile command.");
                }
                return result;
            }

            private static string Value(string[] args, ref int index) {
                if (++index >= args.Length || args[index].StartsWith("--", StringComparison.Ordinal)) { throw new ArgumentException("Missing option value."); }
                return args[index];
            }
        }

        private const string HelpText = """
            VHD Studio automation: JSON CLI and local MCP server

            VhdStudio.Automation.exe capabilities
            VhdStudio.Automation.exe --root DIRECTORY [--allow-write] [--max-size-bytes N] OPERATION [--input FILE]
            VhdStudio.Automation.exe --root DIRECTORY [--allow-write] [--max-size-bytes N] --mcp

            DIRECTORY must already exist on a local drive. New images must be at least 64 MiB,
            aligned to 4096 bytes. The default maximum capacity is 100 GiB.
            Mutation permissions are fixed at startup; --allow-write authorizes creation,
            read-only/writable attachment and safe detachment within that directory.

            CLI input is one JSON object read from stdin (or --input FILE), limited to 64 KiB.
            Omitting input uses {}. stdout contains one JSON result; exit codes are 0 for success,
            1 for an operation error, and 2 for invalid startup arguments or input.

            Operations and input:
              image_list       {}
              image_inspect    {"path":"example.vhdx"}
              image_create     {"path":"example.vhdx","sizeBytes":1073741824,"prepare":true,"fixedSize":false}
              image_attach     {"path":"example.vhdx","readOnly":true}
              image_detach     {"path":"example.vhdx"}
              image_backup     {"path":"example.vhdx","destination":"copy.vhdx"}
              image_compact    {"path":"example.vhdx","backupPath":"before.vhdx","zeroOnly":false}
              image_resize     {"path":"example.vhdx","backupPath":"before.vhdx","sizeBytes":2147483648}
              image_convert    {"path":"example.vhdx","destination":"copy.vhd","fixedSize":false}
              operation_status {"requestId":"UUID returned by an earlier mutation"}
              operation_pending {"path":"example.vhdx"}
              operation_reconcile {"path":"example.vhdx","requestId":"UUID","expectedImageId":"UUID"}

            Backup, compact, resize and convert default to dryRun:true. For execution add
            dryRun:false and expectedImageId from inspection. Use --allow-write --allow-maintenance
            as an elevated Windows user. Only detached, clean standalone VHDX images are supported.
            Pass the dry run's selection as expectedSelection to reject a replaced source file,
            workspace or destination folder. You can choose a fresh name in the same folder.
            Conversion creates a new VHDX or VHD inside --root. Compact and resize first make a
            verified copy. Backup outputs use --backup-root DIRECTORY (defaults to --root).
            Use a separate physical disk or explicitly accept the risk with --allow-same-disk-backup.
            --progress emits JSON lines on stderr. MCP clients can supply a progress token.

            After manual recovery, only the CLI permits operation_reconcile. Use --allow-write
            --confirm-recovery UUID matching the unresolved request. Confirm an output with
            expectedDestinationImageId when present. For a verified missing file, replace its
            ID with confirmMissing:true or confirmDestinationMissing:true respectively.

            Mutation inputs accept an optional requestId UUID. Reuse it only for the identical
            request. Attach/detach also accept expectedImageId from inspection to reject stale
            selections. Inspect final state after an unknown outcome; never retry with a new ID.

            MCP uses stdio, with protocol data on stdout and diagnostics on stderr. Run it as
            the intended Windows user. Create, attach and detach use the VHD Studio service.
            VSUX continues to use its interactive password flow.
            """;
    }
}
