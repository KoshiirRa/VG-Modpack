using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BepInEx;
using BepInEx.Bootstrap;
using BepInEx.Logging;

namespace MainMenuMods
{
    internal sealed class StartupCapture : ILogListener
    {
        private readonly List<StartupFailure> _failures = new List<StartupFailure>();
        private readonly string _marker = $"Main Menu Mods launch {Guid.NewGuid():N}";
        private readonly string _source;
        private readonly DiskLogListener[] _disks;
        private bool _ended;

        public StartupCapture(ManualLogSource source)
        {
            _source = source.SourceName;
            // The marker associates the file with this process, even with AppendLog
            // or when the disk logger has fallen back to a numbered file.
            _disks = Logger.Listeners.OfType<DiskLogListener>()
                .Where(disk => disk.LogWriter != null && (disk.DisplayedLogLevel & LogLevel.Message) != 0)
                .ToArray();
            Logger.Listeners.Add(this);
            if (_disks.Length > 0)
                source.LogMessage(_marker);
        }

        public void LogEvent(object sender, LogEventArgs eventArgs)
        {
            if (eventArgs.Source.SourceName != "BepInEx" || !(eventArgs.Data is string message))
                return;

            lock (_failures)
            {
                if (eventArgs.Level == LogLevel.Message && message == StartupReport.EndMessage)
                    _ended = true;
                if (_ended || (eventArgs.Level != LogLevel.Error && eventArgs.Level != LogLevel.Warning))
                    return;

                var failure = StartupReport.ParseFailure(message);
                if (failure != null)
                    _failures.Add(failure);
            }
        }

        public StartupReport Finish()
        {
            Dispose();
            var loaded = Chainloader.PluginInfos.Values.Select(info =>
                new LoadedMod(info.Metadata.GUID, info.Metadata.Name, info.Metadata.Version));

            bool complete = false;
            var logged = new List<StartupFailure>();
            lock (_failures)
                logged.AddRange(_failures);

            foreach (var disk in _disks)
            {
                try
                {
                    disk.LogWriter.Flush();
                }
                catch (IOException)
                {
                    // The in-memory diagnostics are still usable.
                }
                catch (ObjectDisposedException)
                {
                }
            }

            bool allLevels = _disks.Length == 1 &&
                (_disks[0].DisplayedLogLevel & (LogLevel.Error | LogLevel.Warning | LogLevel.Fatal))
                    == (LogLevel.Error | LogLevel.Warning | LogLevel.Fatal);

            for (int i = 0; _disks.Length > 0 && i <= 4; i++)
            {
                var name = i == 0 ? "LogOutput.log" : $"LogOutput.log.{i}";
                try
                {
                    using var stream = new FileStream(Path.Combine(Paths.BepInExRootPath, name),
                        FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                    using var reader = new StreamReader(stream);
                    var result = StartupReport.ReadLaunch(reader, _marker, _source);
                    logged.AddRange(result.Failures);
                    complete |= allLevels && result.Complete;
                }
                catch (IOException)
                {
                    // BepInEx can have no readable file for this launch.
                }
                catch (UnauthorizedAccessException)
                {
                }
            }

            return new StartupReport(loaded, Chainloader.DependencyErrors, logged, complete);
        }

        public void Dispose() => Logger.Listeners.Remove(this);
    }
}
