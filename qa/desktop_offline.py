"""Run the desktop interaction checks on a private Windows desktop.

From the repository root: python qa/desktop_offline.py
Requires x64 Windows, Python 3.10+, pywin32 and the .NET 8 desktop SDK.
Uses WebView2 DLLs already in windows_native/lib or a local Release/Debug build.
Pass --lib PATH to use another local directory containing both DLLs.
No package downloads, engine, account, audio devices or interactive desktop.
"""
import argparse
import os
from pathlib import Path
import shutil
import subprocess
import tempfile
from uuid import uuid4

QA = Path(__file__).resolve().parent
NATIVE = QA.parent / 'windows_native'
DLLS = ('Microsoft.Web.WebView2.Core.dll', 'WebView2Loader.dll')


def prepare(temp, lib):
    """Keep the real WPF controls, event handlers and JSON transport in a disposable copy."""
    dest = temp / 'windows_native'
    (dest / 'lib').mkdir(parents=True)
    (temp / 'assets').mkdir()
    shutil.copy2(QA.parent / 'assets/icon.ico', temp / 'assets/icon.ico')
    for dll in DLLS:
        shutil.copy2(lib / dll, dest / 'lib' / dll)
    for file in [*NATIVE.glob('*.cs'), NATIVE / 'AgyWorkbench.csproj', QA / 'OfflineDesktopChecks.cs']:
        shutil.copy2(file, dest / file.name)

    def replace(file, start, end, replacement=''):
        # Stop before launching if a constructor or dependency boundary moves.
        path = dest / file
        code = path.read_text('utf-8-sig')
        if code.count(start) != 1:
            raise ValueError(f'Update offline fixture: {file} / {start}')
        i = code.index(start)
        j = code.index(end, i + len(start)) if end else i + len(start)
        path.write_text(code[:i] + replacement + code[j:], 'utf-8')

    replace('EngineClient.cs', 'private readonly HttpClient _http =', 'public int Port',
            'private readonly HttpClient _http = new(OfflineDesktopChecks.Handler) '
            '{ BaseAddress = new Uri("https://offline.invalid/") };\n')
    replace('EngineClient.cs', 'public async Task StartAsync(', 'public async Task<JsonObject> GetAsync(',
            'public Task StartAsync(CancellationToken cancel = default) => throw new NotSupportedException();\n')
    replace('EngineClient.cs', 'public async Task StreamSseAsync(', 'public async Task<JsonObject> UploadAttachmentAsync(',
            'public Task StreamSseAsync(string path, Action<JsonObject> onEvent, CancellationToken cancel) '
            '=> throw new NotSupportedException();\n')
    replace('GrokBotAvatar.cs', 'bool hasCursor = GetCursorPos(out POINT cur);', None,
            'bool hasCursor = false; POINT cur = default;')
    # Suppress production side effects only. No changes to submission, routing or approval code.
    def window(start, end, replacement=''):
        replace('MainWindow.cs', start, end, replacement)

    window('VoiceEngine = new HeadlessVoiceEngine', 'Title = "StarBot',
           'VoiceEngine = null!; Pet = null!; TrayService = null!;\n')
    window('_p2pView = new P2pWorkstationView', 'var splitterTpl =', '_p2pView = null!; _p2pHasRoom = false;\n')
    window('_cloudPcView = new CloudPcWorkstationView', 'stageHost.Children.Add(_splitStageGrid);',
           '_cloudPcView = null!; _cloudPcConfigured = _cloudPcOnline = false;\n')
    window('Loaded += (_, _) => _ = _cloudPcView.RefreshStatusBadgeAsync();', None)
    window('VoiceEngine.PhaseChanged +=', '_pollTimer =')
    window('private readonly NativeMicRecorder _micRecorder = new();', None,
           'private readonly NativeMicRecorder _micRecorder = null!;')
    window('_micRecorder.LevelChanged +=', 'PreviewKeyDown += async (_, e) =>')
    window('Loaded += async (_, _) =>\n        {\n            await InitializeWorkbenchAsync();', 'Closed += (_, _) =>')
    window('_micRecorder.Dispose();', 'VoiceEngine.Dispose();')
    window('VoiceEngine.Dispose();', None)
    window('Pet.UpdateState(VoiceEngine.IsCallActive, awaitingApproval, runningCount, hasDraft);', None)
    return dest


def exercise(dotnet, assembly, temp, env):
    import win32api
    import win32con
    import win32event
    import win32process
    import win32service

    name = 'StarBotOffline' + uuid4().hex
    desktop = win32service.CreateDesktop(name, 0, win32con.GENERIC_ALL, None)
    startup = win32process.STARTUPINFO()
    startup.lpDesktop = 'winsta0\\' + name
    flags = win32con.CREATE_UNICODE_ENVIRONMENT | 0x08000000  # CREATE_NO_WINDOW
    handle, thread, _, _ = win32process.CreateProcess(
        dotnet, subprocess.list2cmdline([dotnet, str(assembly), name]), None, None, False,
        flags, env, str(temp), startup)
    thread.Close()
    try:
        if win32event.WaitForSingleObject(handle, 60000) != 0:
            win32api.TerminateProcess(handle, 2)
            win32event.WaitForSingleObject(handle, 5000)
            raise TimeoutError('Desktop checks timed out')
        report = temp / 'checks.txt'
        if report.exists():
            print(report.read_text('utf-8'), end='')
        if win32process.GetExitCodeProcess(handle) != 0 or not report.exists():
            raise SystemExit('Desktop checks failed')
    finally:
        handle.Close()
        del desktop


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--lib', type=Path)
    parser.add_argument('--scratch', type=Path, help='parent directory for the disposable build')
    args = parser.parse_args()
    dotnet = shutil.which('dotnet')
    if os.name != 'nt' or not dotnet:
        parser.error('Requires Windows and dotnet on PATH')
    paths = [args.lib] if args.lib else [NATIVE / 'lib', *NATIVE.glob('bin/*/net8.0-windows/win-x64')]
    lib = next((p for p in paths if all((p / name).is_file() for name in DLLS)), None)
    if not lib:
        parser.error('Provide --lib with both local DLLs: ' + ', '.join(DLLS))
    with tempfile.TemporaryDirectory(prefix='starbot-offline-', dir=args.scratch) as tmp:
        root = Path(tmp).resolve()
        source = prepare(root, lib)
        env = {k: os.environ[k] for k in ('SYSTEMROOT', 'WINDIR', 'PROCESSOR_ARCHITECTURE', 'NUMBER_OF_PROCESSORS')}
        for key in ('TEMP', 'TMP', 'HOME', 'USERPROFILE', 'APPDATA', 'LOCALAPPDATA', 'DOTNET_CLI_HOME',
                    'NUGET_PACKAGES', 'ProgramData', 'DOTNET_BUNDLE_EXTRACT_BASE_DIR'):
            (root / key).mkdir()
            env[key] = str(root / key)
        env.update(DOTNET_ROOT=str(Path(dotnet).parent), PATH=str(root), DOTNET_CLI_TELEMETRY_OPTOUT='1',
                   DOTNET_NOLOGO='1', DOTNET_GENERATE_ASPNET_CERTIFICATE='false', AGY_DISABLE_P2P='1',
                   DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE='true', MSBUILDDISABLENODEREUSE='1')
        config = root / 'NuGet.Config'
        config.write_text('<configuration><packageSources><clear/></packageSources></configuration>')
        sdk = {k: os.environ[k] for k in ('ProgramFiles', 'ProgramFiles(x86)', 'ProgramW6432') if k in os.environ}
        subprocess.run([dotnet, 'build', 'AgyWorkbench.csproj', '-c', 'Release', '--disable-build-servers',
                        '-p:StartupObject=AgyWorkbench.OfflineDesktopChecks', '-p:UseSharedCompilation=false',
                        '-p:NuGetAudit=false', '-p:RestoreConfigFile=' + str(config), '--verbosity', 'quiet'],
                       cwd=source, env=env | sdk, timeout=150, check=True)
        exercise(dotnet, source / 'bin/Release/net8.0-windows/win-x64/StarBot.dll', root, env)


if __name__ == '__main__':
    main()
