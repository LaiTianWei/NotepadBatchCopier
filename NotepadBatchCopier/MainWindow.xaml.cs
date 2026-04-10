using PropertyChanged;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Threading;
using TianWeiToolsPro.Common.Extensions;
using TianWeiToolsPro.Service;
using Clipboard = System.Windows.Clipboard;
using Microsoft.Win32;

namespace NotepadBatchCopier;

[AddINotifyPropertyChangedInterface]
public partial class MainWindow : TianWeiToolsPro.Controls.FilletWindow
{
    private const int RetryCount = 3;
    private const int EM_SETSEL = 0x00B1;
    private const int WM_COPY = 0x0301;
    private const int SW_SHOWMINNOACTIVE = 7;
    private static readonly TimeSpan processReadyTimeout = TimeSpan.FromSeconds(10);
    private readonly NotepadAutomationWorker automationWorker;
    private readonly Stopwatch executionStopwatch = new();
    private readonly DispatcherTimer elapsedTimer;
    private int completedFileCount;

    public string SourceFolder { get; set; } = string.Empty;

    public string TargetFolder { get; set; } = string.Empty;

    public bool IncludeHiddenFiles { get; set; } = true;

    public string DirectCopyExtensions { get; set; } = ".dll;.pdf;.xlsx;.xls;.word";

    public int WaitMilliseconds{ get; set; } = 20;

    public bool IsRunEnabled { get; set; } = true;

    public string StatusText { get; set; } = "等待执行";

    public double ProgressMaximum { get; set; } = 1;

    public double ProgressValue { get; set; }

    public string ProgressText { get; set; } = "0/0";

    public string ElapsedTimeText { get; set; } = "耗时：00:00:00";

    public string LogText { get; set; } = string.Empty;

    public string FailedLogText { get; set; } = string.Empty;

    public string PreviewText { get; set; } = string.Empty;

    private sealed record AutomationRequest(string SourcePath, int WaitMilliseconds, TaskCompletionSource<string> CompletionSource);

    private sealed record FileProcessResult(string RelativePath, bool IsSuccess, bool UsedNotepad, string? CopiedText, string? ErrorMessage);

    private sealed class NotepadAutomationWorker : IDisposable
    {
        private readonly BlockingCollection<AutomationRequest> queue = [];
        private readonly Func<string, int, string> copyAction;
        private readonly Thread thread;
        private bool disposed;

        public NotepadAutomationWorker(Func<string, int, string> copyAction)
        {
            this.copyAction = copyAction;
            thread = new Thread(ProcessQueue)
            {
                IsBackground = true,
                Name = "NotepadAutomationThread",
            };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
        }

        public Task<string> CopyAsync(string sourcePath, int waitMilliseconds)
        {
            ObjectDisposedException.ThrowIf(disposed, this);

            var completionSource = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            queue.Add(new AutomationRequest(sourcePath, waitMilliseconds, completionSource));
            return completionSource.Task;
        }

        private void ProcessQueue()
        {
            foreach (var request in queue.GetConsumingEnumerable())
            {
                try
                {
                    var copiedText = copyAction(request.SourcePath, request.WaitMilliseconds);
                    request.CompletionSource.TrySetResult(copiedText);
                }
                catch (Exception ex)
                {
                    request.CompletionSource.TrySetException(ex);
                }
            }
        }

        public void Dispose()
        {
            if (disposed)
            {
                return;
            }

            disposed = true;
            queue.CompleteAdding();
            thread.Join(TimeSpan.FromSeconds(5));
            queue.Dispose();
        }
    }

    public MainWindow()
    {
        InitializeComponent();
        DataContext = this;
        automationWorker = new NotepadAutomationWorker(CopyFileContentWithNotepadCore);
        elapsedTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(1),
        };
        elapsedTimer.Tick += ElapsedTimer_Tick;
        Closed += MainWindow_Closed;
        ResetProgress(0);
        UpdateElapsedTime();
    }

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(nint hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    private static extern nint FindWindowEx(nint parentHandle, nint childAfter, string? className, string? windowTitle);

    [DllImport("user32.dll")]
    private static extern nint SendMessage(nint hWnd, int msg, nint wParam, nint lParam);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(nint hWnd, int nCmdShow);

    private void MainWindow_Closed(object? sender, EventArgs e)
    {
        elapsedTimer.Stop();
        automationWorker.Dispose();
    }

    private void ElapsedTimer_Tick(object? sender, EventArgs e)
    {
        UpdateElapsedTime();
    }

    private void BrowseSourceButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = "选择源目录",
            Multiselect = false,
        };

        if (Directory.Exists(SourceFolder))
        {
            dialog.FolderName = SourceFolder;
        }

        if (dialog.ShowDialog(this) == true)
        {
            SourceFolder = dialog.FolderName;
        }
    }

    private void BrowseTargetButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = "选择目标目录",
            Multiselect = false,
        };

        if (Directory.Exists(TargetFolder))
        {
            dialog.FolderName = TargetFolder;
        }

        if (dialog.ShowDialog(this) == true)
        {
            TargetFolder = dialog.FolderName;
        }
    }

    private async void RunAutomationButton_Click(object sender, RoutedEventArgs e)
    {
        var sourceRoot = SourceFolder.Trim();
        var targetRoot = TargetFolder.Trim();
        var includeHiddenFiles = IncludeHiddenFiles;
        var directCopyExtensions = GetDirectCopyExtensions();

        if (WaitMilliseconds.InRange(5, 5000)==false)
        {
            MsgBoxService.ShowError("等待时间请输入 5 到 5000 之间的整数毫秒值。");
            return;
        }

        if (!Directory.Exists(sourceRoot))
        {
            MsgBoxService.ShowError("请先选择存在的源目录。");
            return;
        }

        if (string.IsNullOrWhiteSpace(targetRoot))
        {
            MsgBoxService.ShowError("请先选择目标目录。");
            return;
        }

        Directory.CreateDirectory(targetRoot);

        var filesToProcess = EnumerateFilesExcludingBuildFolders(sourceRoot, includeHiddenFiles)
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (filesToProcess.Count == 0)
        {
            MsgBoxService.ShowInfos("源目录下没有找到可处理的文件。");
            return;
        }

        IsRunEnabled = false;
        PreviewText = string.Empty;
        LogText = string.Empty;
        FailedLogText = string.Empty;
        ResetProgress(filesToProcess.Count);
        StartExecutionTimer();
        UpdateStatus("执行中...");
        AppendLog($"源目录：{sourceRoot}");
        AppendLog($"目标目录：{targetRoot}");
        AppendLog(includeHiddenFiles? "过滤规则：递归处理全部文件，排除 bin、obj、.git、.vs 文件夹，以及系统文件/目录" : "过滤规则：递归处理全部文件，排除 bin、obj、.git、.vs 文件夹，以及隐藏或系统文件/目录");
        AppendLog($"直接复制扩展名：{(directCopyExtensions.Count == 0 ? "无" : string.Join(", ", directCopyExtensions.OrderBy(x => x, StringComparer.OrdinalIgnoreCase)))}");
        AppendLog($"等待时间：{WaitMilliseconds} ms，失败重试次数：{RetryCount}");
        AppendLog($"待处理文件数：{filesToProcess.Count}");

        try
        {
            var notepadCopiedCount = 0;
            var directCopiedCount = 0;
            var failures = new List<string>();

            for (var index = 0; index < filesToProcess.Count; index++)
            {
                var sourceFile = filesToProcess[index];
                var relativePath = Path.GetRelativePath(sourceRoot, sourceFile);
                var targetFile = Path.Combine(targetRoot, relativePath);
                UpdateStatus($"复制中... {index + 1}/{filesToProcess.Count}");

                var result = await ProcessFileWithRetryAsync(sourceFile, targetFile, relativePath, directCopyExtensions, WaitMilliseconds);

                if (result.IsSuccess)
                {
                    if (result.UsedNotepad)
                    {
                        notepadCopiedCount++;
                        PreviewText = result.CopiedText ?? string.Empty;
                    }
                    else
                    {
                        directCopiedCount++;
                    }
                }

                if (!result.IsSuccess)
                {
                    failures.Add($"{relativePath}：{result.ErrorMessage}");
                }

                ReportFileCompletion(result.RelativePath, result.IsSuccess, result.ErrorMessage, filesToProcess.Count);
            }

            UpdateStatus("汇总中...");
            var summary = await Task.Run(() => BuildSummary(filesToProcess.Count, notepadCopiedCount, directCopiedCount, failures.Count));
            AppendLog(summary);

            var totalFailed = failures.Count;
            var successCount = notepadCopiedCount + directCopiedCount;

            if (totalFailed == 0)
            {
                UpdateStatus("执行完成");
                MsgBoxService.ShowInfos($"处理完成，共成功保存 {successCount} 个文件。");
            }
            else
            {
                UpdateStatus("部分失败");
                MsgBoxService.ShowInfos($"处理完成，成功 {successCount} 个，失败 {totalFailed} 个。请查看执行日志。");
            }
        }
        catch (Exception ex)
        {
            UpdateStatus("执行失败");
            AppendLog($"执行失败：{ex.Message}");
            MsgBoxService.ShowError($"执行失败：{ex.Message}");
        }
        finally
        {
            StopExecutionTimer();
            IsRunEnabled = true;
        }
    }

    private string CopyFileContentWithNotepadCore(string sourcePath, int waitMilliseconds)
    {
        Clipboard.Clear();

        using var process = Process.Start(new ProcessStartInfo("notepad.exe", $"\"{sourcePath}\"")
        {
            UseShellExecute = true,
            WindowStyle = ProcessWindowStyle.Minimized,
        }) ?? throw new InvalidOperationException("无法启动记事本。请确认系统中可以正常运行 notepad.exe。");

        try
        {
            WaitForProcessReady(process, processReadyTimeout);

            var mainWindowHandle = WaitForMainWindow(process, processReadyTimeout, waitMilliseconds);
            ShowWindow(mainWindowHandle, SW_SHOWMINNOACTIVE);
            Thread.Sleep(waitMilliseconds);

            var mainWindow = AutomationElement.FromHandle(mainWindowHandle)
                ?? throw new InvalidOperationException("无法获取记事本主窗口的自动化对象。");

            var editor = FindEditor(mainWindow)
                ?? throw new InvalidOperationException("未找到记事本编辑控件。");
            var editorHandle = GetEditorHandle(mainWindowHandle, editor);
            if (editorHandle == nint.Zero)
            {
                throw new InvalidOperationException("无法获取记事本编辑控件句柄。");
            }

            SelectAllAndCopy(editorHandle);

            return WaitForClipboardText(processReadyTimeout, waitMilliseconds);
        }
        finally
        {
            CloseProcess(process);
        }
    }

    private static AutomationElement? FindEditor(AutomationElement window)
    {
        return window.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Document))
            ?? window.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit));
    }

    private static nint GetEditorHandle(nint mainWindowHandle, AutomationElement editor)
    {
        var editorHandle = new nint(editor.Current.NativeWindowHandle);
        if (editorHandle != nint.Zero)
        {
            return editorHandle;
        }

        editorHandle = FindDescendantWindowByClass(mainWindowHandle, "RichEditD2DPT");
        if (editorHandle != nint.Zero)
        {
            return editorHandle;
        }

        return FindDescendantWindowByClass(mainWindowHandle, "Edit");
    }

    private static nint FindDescendantWindowByClass(nint parentHandle, string className)
    {
        var childHandle = FindWindowEx(parentHandle, nint.Zero, null, null);
        while (childHandle != nint.Zero)
        {
            var matched = FindWindowEx(parentHandle, nint.Zero, className, null);
            if (matched != nint.Zero)
            {
                return matched;
            }

            var nested = FindDescendantWindowByClass(childHandle, className);
            if (nested != nint.Zero)
            {
                return nested;
            }

            childHandle = FindWindowEx(parentHandle, childHandle, null, null);
        }

        return nint.Zero;
    }

    private static void SelectAllAndCopy(nint editorHandle)
    {
        SendMessage(editorHandle, EM_SETSEL, nint.Zero, new nint(-1));
        SendMessage(editorHandle, WM_COPY, nint.Zero, nint.Zero);
    }

    private static void SaveTextToFile(string targetPath, string text)
    {
        var targetDirectory = Path.GetDirectoryName(targetPath);
        if (!string.IsNullOrWhiteSpace(targetDirectory))
        {
            Directory.CreateDirectory(targetDirectory);
        }

        var encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: true);
        File.WriteAllText(targetPath, text, encoding);
    }

    private static void CopyFileDirect(string sourcePath, string targetPath)
    {
        var targetDirectory = Path.GetDirectoryName(targetPath);
        if (!string.IsNullOrWhiteSpace(targetDirectory))
        {
            Directory.CreateDirectory(targetDirectory);
        }

        File.Copy(sourcePath, targetPath, overwrite: true);
    }

    private async Task<FileProcessResult> ProcessFileWithRetryAsync(string sourceFile, string targetFile, string relativePath, HashSet<string> directCopyExtensions, int waitMilliseconds)
    {
        var shouldDirectCopy = ShouldDirectCopy(sourceFile, directCopyExtensions);

        for (var attempt = 1; attempt <= RetryCount; attempt++)
        {
            try
            {
                if (shouldDirectCopy)
                {
                    await CopyFileDirectAsync(sourceFile, targetFile);
                    return new FileProcessResult(relativePath, true, false, null, null);
                }

                var copiedText = await automationWorker.CopyAsync(sourceFile, waitMilliseconds);
                await SaveCopiedContentAsync(targetFile, copiedText);
                return new FileProcessResult(relativePath, true, true, copiedText, null);
            }
            catch (Exception ex)
            {
                if (attempt >= RetryCount)
                {
                    return new FileProcessResult(relativePath, false, !shouldDirectCopy, null, ex.Message);
                }

                AppendLog($"重试 {attempt}/{RetryCount}：{relativePath}，原因：{ex.Message}");
                await Task.Delay(waitMilliseconds);
            }
        }

        return new FileProcessResult(relativePath, false, !shouldDirectCopy, null, "处理失败");
    }

    private static Task SaveCopiedContentAsync(string targetPath, string copiedText)
    {
        return Task.Run(() => SaveTextToFile(targetPath, copiedText));
    }

    private static Task CopyFileDirectAsync(string sourcePath, string targetPath)
    {
        return Task.Run(() => CopyFileDirect(sourcePath, targetPath));
    }

    private static string BuildSummary(int totalFiles, int notepadCopiedCount, int directCopiedCount, int failedCount)
    {
        return $"批量处理完成：总计 {totalFiles} 个文件，记事本复制成功 {notepadCopiedCount} 个，直接复制 {directCopiedCount} 个，失败 {failedCount} 个。";
    }

    private HashSet<string> GetDirectCopyExtensions()
    {
        return DirectCopyExtensions
            .Split([',', ';', ' ', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Select(value => value.Trim())
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(value => value.StartsWith('.') ? value : $".{value}")
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    private static bool ShouldDirectCopy(string sourcePath, HashSet<string> directCopyExtensions)
    {
        if (directCopyExtensions.Count == 0)
        {
            return false;
        }

        return directCopyExtensions.Contains(Path.GetExtension(sourcePath));
    }

    private static IEnumerable<string> EnumerateFilesExcludingBuildFolders(string sourceRoot, bool includeHiddenFiles)
    {
        var pendingDirectories = new Stack<string>();
        pendingDirectories.Push(sourceRoot);

        while (pendingDirectories.Count > 0)
        {
            var currentDirectory = pendingDirectories.Pop();

            foreach (var subDirectory in Directory.EnumerateDirectories(currentDirectory))
            {
                var directoryName = Path.GetFileName(subDirectory);
                if (ShouldSkipDirectory(subDirectory, directoryName, includeHiddenFiles))
                {
                    continue;
                }

                pendingDirectories.Push(subDirectory);
            }

            foreach (var filePath in Directory.EnumerateFiles(currentDirectory))
            {
                if (ShouldSkipFile(filePath, includeHiddenFiles))
                {
                    continue;
                }
                yield return filePath;
            }
        }
    }

    private static bool ShouldSkipDirectory(string directoryPath, string directoryName, bool includeHiddenFiles)
    {
        if (string.Equals(directoryName, "bin", StringComparison.OrdinalIgnoreCase)
            || string.Equals(directoryName, "obj", StringComparison.OrdinalIgnoreCase)
            || string.Equals(directoryName, ".git", StringComparison.OrdinalIgnoreCase)
            || string.Equals(directoryName, ".vs", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return HasExcludedAttributes(directoryPath, includeHiddenFiles);
    }

    private static bool ShouldSkipFile(string filePath, bool includeHiddenFiles)
    {
        return HasExcludedAttributes(filePath, includeHiddenFiles);
    }

    private static bool HasExcludedAttributes(string path, bool includeHiddenFiles)
    {
        try
        {
            var attributes = File.GetAttributes(path);
            var isHidden = (attributes & FileAttributes.Hidden) != 0;
            var isSystem = (attributes & FileAttributes.System) != 0;

            return isSystem || (!includeHiddenFiles && isHidden);
        }
        catch
        {
            return true;
        }
    }


    private void ResetProgress(int totalFiles)
    {
        completedFileCount = 0;
        ProgressMaximum = totalFiles > 0 ? totalFiles : 1;
        ProgressValue = 0;
        ProgressText = $"0/{totalFiles}";
    }

    private void ReportFileCompletion(string relativePath, bool isSuccess, string? errorMessage, int totalFiles)
    {
        completedFileCount++;
        ProgressValue = Math.Min(completedFileCount, totalFiles);
        ProgressText = $"{completedFileCount}/{totalFiles}";

        if (isSuccess)
        {
            AppendLog($"已完成：{relativePath}");
        }
        else
        {
            AppendLog($"失败：{relativePath}，原因：{errorMessage}");
            AppendFailedLog($"{relativePath} | {errorMessage}");
        }
    }

    private void StartExecutionTimer()
    {
        executionStopwatch.Restart();
        UpdateElapsedTime();
        elapsedTimer.Start();
    }

    private void StopExecutionTimer()
    {
        elapsedTimer.Stop();
        if (executionStopwatch.IsRunning)
        {
            executionStopwatch.Stop();
        }

        UpdateElapsedTime();
    }

    private void UpdateElapsedTime()
    {
        var elapsed = executionStopwatch.Elapsed;
        ElapsedTimeText = $"耗时：{elapsed:hh\\:mm\\:ss}";
    }

    private static void WaitForProcessReady(Process process, TimeSpan timeout)
    {
        process.WaitForInputIdle((int)timeout.TotalMilliseconds);
    }

    private static nint WaitForMainWindow(Process process, TimeSpan timeout, int waitMilliseconds)
    {
        var startedAt = DateTime.UtcNow;

        while (DateTime.UtcNow - startedAt < timeout)
        {
            process.Refresh();
            if (process.MainWindowHandle != nint.Zero)
            {
                return process.MainWindowHandle;
            }

            Thread.Sleep(Math.Max(20, waitMilliseconds / 2));
        }

        throw new TimeoutException("等待记事本主窗口超时。请确认记事本可以正常打开文件。");
    }

    private static string WaitForClipboardText(TimeSpan timeout, int waitMilliseconds)
    {
        var startedAt = DateTime.UtcNow;

        while (DateTime.UtcNow - startedAt < timeout)
        {
            try
            {
                if (Clipboard.ContainsText())
                {
                    return Clipboard.GetText();
                }
            }
            catch (COMException)
            {
            }

            Thread.Sleep(Math.Max(20, waitMilliseconds / 3));
        }

        throw new TimeoutException("未能在预期时间内读取到复制的文本内容。");
    }

    private static void CloseProcess(Process process)
    {
        if (process.HasExited)
        {
            return;
        }

        process.CloseMainWindow();
        if (process.WaitForExit(300))
        {
            return;
        }

        if (!process.HasExited)
        {
            process.Kill(entireProcessTree: true);
        }
    }

    private void UpdateStatus(string status)
    {
        StatusText = status;
    }

    private void AppendLog(string message)
    {
        LogText += $"[{DateTime.Now:HH:mm:ss}] {message}{Environment.NewLine}";
        LogTextBox.ScrollToEnd();
    }

    private void AppendFailedLog(string message)
    {
        FailedLogText += $"[{DateTime.Now:HH:mm:ss}] {message}{Environment.NewLine}";
        FailedLogTextBox.ScrollToEnd();
    }
}