using ModderLords.ServerReporter;

// ModderLords.ServerReporter <data folder> <up|restarting|stopped|down>
// Run by report.sh on a Live Server's machine. systemd hands it the key as the credential "live".
if (args.Length < 2) { Console.Error.WriteLine("usage: ModderLords.ServerReporter <data folder> <up|restarting|stopped|down>"); return 2; }
var credentials = Environment.GetEnvironmentVariable("CREDENTIALS_DIRECTORY");
var settings = credentials is null ? null : LiveServerSettings.Read(Path.Combine(credentials, "live"), Path.Combine(args[0], RunFolder.LiveFile));
if (settings is null) { Console.Error.WriteLine("[ModderLords] this server's Live Server settings are missing or damaged; run remote live again"); return 1; }

using var http = new HttpClient();
http.DefaultRequestHeaders.Add(LiveServerSettings.KeyHeader, settings.Key);
var reporter = new Reporter(http, settings, args[0], line => Console.WriteLine("[ModderLords] " + line));
await reporter.SendRunsAsync();
return await reporter.SendStatusAsync(args[1]) ? 0 : 1;
