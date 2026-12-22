using System.ComponentModel;
using System.Diagnostics;

namespace Precept.Dashboard.Projects;

internal sealed class ProcessRunner : IProcessRunner
{
    // How long output may trail the exit. A grandchild that inherited the pipes - a build server,
    // an MSBuild node kept for reuse - holds them open long after the process itself is gone, and
    // waiting for their end of file would leave a finished build looking busy until it exits.
    private static readonly TimeSpan DrainGrace = TimeSpan.FromSeconds(5);

    public IRunningProcess Start(ProcessSpec spec, Action<string> onLine)
    {
        var info = new ProcessStartInfo(spec.FileName)
        {
            WorkingDirectory = spec.WorkingDirectory,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,

            // Closed straight away below: a build or test app that asks a question gets end of file
            // instead of waiting on the dashboard's own terminal for an answer nobody can give.
            RedirectStandardInput = true,
            CreateNoWindow = true,
        };

        foreach (var argument in spec.Arguments)
        {
            info.ArgumentList.Add(argument);
        }

        foreach (var (name, value) in spec.Environment)
        {
            // Replaces the one inherited from the dashboard, however that one is spelled.
            foreach (var inherited in info.Environment.Keys.Where(key => VariableNames.Identity(key) == VariableNames.Identity(name)).ToList())
            {
                info.Environment.Remove(inherited);
            }

            info.Environment[name] = value;
        }

        return new Running(info, onLine);
    }

    private sealed class Running : IRunningProcess
    {
        private readonly Process _process;
        private readonly Lock _gate = new();
        private readonly TaskCompletionSource _exited = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _stdoutDone = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _stderrDone = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private bool _finished;

        public int Id { get; private set; }

        public Running(ProcessStartInfo info, Action<string> onLine)
        {
            _process = new Process { StartInfo = info, EnableRaisingEvents = true };

            // stdout and stderr arrive on different threads; one at a time here, so no caller has to lock.
            var lineGate = new Lock();
            _process.OutputDataReceived += (_, e) => Deliver(e.Data, _stdoutDone);
            _process.ErrorDataReceived += (_, e) => Deliver(e.Data, _stderrDone);
            _process.Exited += (_, _) => _exited.TrySetResult();

            void Deliver(string? line, TaskCompletionSource done)
            {
                if (line is null)
                {
                    done.TrySetResult();
                    return;
                }

                lock (lineGate)
                {
                    onLine(line);
                }
            }

            try
            {
                _process.Start();
                Id = _process.Id;
            }
            catch
            {
                _process.Dispose();
                throw;
            }

            _process.StandardInput.Close();
            _process.BeginOutputReadLine();
            _process.BeginErrorReadLine();
            Exited = WaitAsync();
        }

        public Task<int> Exited { get; }

        public void Kill()
        {
            lock (_gate)
            {
                if (_finished)
                {
                    return;
                }

                try
                {
                    _process.Kill(entireProcessTree: true);
                }
                catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
                {
                    // Exited between the check and the kill, or a child ended while the tree was walked.
                }
            }
        }

        private async Task<int> WaitAsync()
        {
            await _exited.Task.ConfigureAwait(false);
            await Task.WhenAny(Task.WhenAll(_stdoutDone.Task, _stderrDone.Task), Task.Delay(DrainGrace)).ConfigureAwait(false);

            lock (_gate)
            {
                var code = _process.ExitCode;
                _finished = true;
                _process.Dispose();
                return code;
            }
        }
    }
}
