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
using NotepadBatchCopier.Services;

namespace NotepadBatchCopier.Views;

[AddINotifyPropertyChangedInterface]
/// <summary> 批量使用记事本复制文件内容到目标目录的主窗口。 </summary>
public partial class MainWindow : TianWeiToolsPro.Controls.FilletWindow
{
    /// <summary> 单个文件处理失败后的最大重试次数。 </summary>
    private const int RetryCount = 3;

    /// <summary> 编辑控件全选消息。 </summary>
    private const int EM_SETSEL = 0x00B1;

    /// <summary> 编辑控件复制消息。 </summary>
    private const int WM_COPY = 0x0301;

    /// <summary> 以最小化且不激活的方式显示窗口。 </summary>
    private const int SW_SHOWMINNOACTIVE = 7;

    /// <summary> 记事本进程就绪等待超时时间。 </summary>
    private static readonly TimeSpan processReadyTimeout = TimeSpan.FromSeconds(10);

    /// <summary> 写入文本文件时统一使用的 UTF-8 BOM 编码。 </summary>
    private static readonly UTF8Encoding utf8BomEncoding = new(encoderShouldEmitUTF8Identifier: true);

    /// <summary> 单线程串行执行记事本自动化复制操作的后台工作器。 </summary>
    private readonly NotepadAutomationWorker automationWorker;

    /// <summary> 统计本次执行耗时的秒表。 </summary>
    private readonly Stopwatch executionStopwatch = new();

    /// <summary> 定时刷新耗时显示的计时器。 </summary>
    private readonly DispatcherTimer elapsedTimer;

    /// <summary> 当前已完成汇报的文件数量。 </summary>
    private int completedFileCount;

    /// <summary> 源目录路径。 </summary>
    public string SourceFolder { get; set; } = string.Empty;

    /// <summary> 目标目录路径。 </summary>
    public string TargetFolder { get; set; } = string.Empty;

    /// <summary> 是否包含隐藏文件。 </summary>
    public bool IncludeHiddenFiles { get; set; } = true;

    /// <summary> 直接复制而不经记事本读取的扩展名列表。 </summary>
    public string DirectCopyExtensions { get; set; } = ".dll|.pdf|.xlsx|.xls|.word";

    /// <summary> 直接整目录复制的文件夹名称列表。 </summary>
    public string DirectCopyFolderNames { get; set; } = ".git";

    /// <summary> 遍历时需要忽略的文件夹名称列表。 </summary>
    public string IgnoredFolderNames { get; set; } = "bin|obj|.vs";

    /// <summary> 自动化等待毫秒数。 </summary>
    public int WaitMilliseconds { get; set; } = 5;

    /// <summary> 是否允许点击执行按钮。 </summary>
    public bool IsRunEnabled { get; set; } = true;

    /// <summary> 当前状态文本。 </summary>
    public string StatusText { get; set; } = "等待执行";

    /// <summary> 进度条最大值。 </summary>
    public double ProgressMaximum { get; set; } = 1;

    /// <summary> 当前进度值。 </summary>
    public double ProgressValue { get; set; }

    /// <summary> 进度显示文本。 </summary>
    public string ProgressText { get; set; } = "0/0";

    /// <summary> 执行耗时显示文本。 </summary>
    public string ElapsedTimeText { get; set; } = "耗时：00:00:00";


    /// <summary> 记事本自动化复制请求。 </summary>
    private sealed record AutomationRequest(string SourcePath, int WaitMilliseconds, TaskCompletionSource<string> CompletionSource);

    /// <summary> 单个待处理复制项。 </summary>
    private sealed record CopyWorkItem(string SourcePath, string RelativePath, bool IsDirectCopyFolder);

    /// <summary> 单个复制项处理结果。 </summary>
    private sealed record FileProcessResult(string RelativePath, bool IsSuccess, bool UsedNotepad, string CopiedText, string ErrorMessage, int ProcessedFileCount, IReadOnlyList<string> FailureMessages);

    /// <summary> 在独立 STA 线程中串行执行记事本自动化复制的工作器。 </summary>
    private sealed class NotepadAutomationWorker : IDisposable
    {
        /// <summary> 自动化请求队列。 </summary>
        private readonly BlockingCollection<AutomationRequest> queue = [];

        /// <summary> 执行队列处理的后台线程。 </summary>
        private readonly Thread thread;

        /// <summary> 工作器是否已释放。 </summary>
        private bool disposed;

        /// <summary> 初始化一个新的后台自动化工作器并立即启动处理线程。 </summary>
        public NotepadAutomationWorker()
        {
            thread = new Thread(ProcessQueue)
            {
                IsBackground = true,
                Name = "NotepadAutomationThread",
            };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
        }

        /// <summary> 将文件复制任务加入队列，并返回复制完成后的文本内容。 </summary>
        public Task<string> CopyAsync(string sourcePath, int waitMilliseconds)
        {
            ObjectDisposedException.ThrowIf(disposed, this);

            var completionSource = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            queue.Add(new AutomationRequest(sourcePath, waitMilliseconds, completionSource));
            return completionSource.Task;
        }

        /// <summary> 持续消费队列中的请求，并在 STA 线程中执行记事本自动化。 </summary>
        private void ProcessQueue()
        {
            foreach (var request in queue.GetConsumingEnumerable())
            {
                try
                {
                    var copiedText = CopyFileContentWithNotepadCore(request.SourcePath, request.WaitMilliseconds);
                    request.CompletionSource.TrySetResult(copiedText);
                }
                catch (Exception ex)
                {
                    request.CompletionSource.TrySetException(ex);
                }
            }
        }

        /// <summary> 停止接收新任务并释放内部线程资源。 </summary>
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

    /// <summary> 初始化主窗口、绑定上下文并准备自动化工作器。 </summary>
    public MainWindow()
    {
        InitializeComponent();
        DataContext = this;
        automationWorker = new NotepadAutomationWorker();
        elapsedTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(1),
        };
        elapsedTimer.Tick += ElapsedTimer_Tick;
        Closed += MainWindow_Closed;
        ResetProgress(0);
        UpdateElapsedTime();
    }

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    private static extern nint FindWindowEx(nint parentHandle, nint childAfter, string className, string windowTitle);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(nint hWnd, StringBuilder className, int maxCount);

    [DllImport("user32.dll")]
    private static extern nint SendMessage(nint hWnd, int msg, nint wParam, nint lParam);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(nint hWnd, int nCmdShow);

    /// <summary> 在窗口关闭时停止计时并释放自动化工作器。 </summary>
    private void MainWindow_Closed(object sender, EventArgs e)
    {
        elapsedTimer.Stop();
        automationWorker.Dispose();
    }

    /// <summary> 每秒刷新一次界面上的耗时显示。 </summary>
    private void ElapsedTimer_Tick(object sender, EventArgs e)
    {
        UpdateElapsedTime();
    }

    /// <summary> 选择源目录并回填到界面。 </summary>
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

    /// <summary> 选择目标目录并回填到界面。 </summary>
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

    /// <summary> 校验参数、遍历文件并按策略执行批量复制。 </summary>
    private async void RunAutomationButton_Click(object sender, RoutedEventArgs e)
    {
        var sourceRoot = SourceFolder.Trim();
        var targetRoot = TargetFolder.Trim();
        var includeHiddenFiles = IncludeHiddenFiles;
        var directCopyExtensions = GetDirectCopyExtensions();
        var directCopyFolderNames = GetDirectCopyFolderNames();
        var ignoredFolderNames = GetIgnoredFolderNames();

        if (WaitMilliseconds.InRange(5, 5000) == false)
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

        var workItems = EnumerateCopyWorkItems(sourceRoot, includeHiddenFiles, ignoredFolderNames, directCopyFolderNames)
            .OrderBy(item => item.RelativePath, StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (workItems.Count == 0)
        {
            MsgBoxService.ShowInfos("源目录下没有找到可处理的文件。");
            return;
        }

        IsRunEnabled = false;
        ResetProgress(workItems.Count);
        StartExecutionTimer();
        UpdateStatus("执行中...");
        AppendLog($"源目录：{sourceRoot}");
        AppendLog($"目标目录：{targetRoot}");
        AppendLog(includeHiddenFiles ? "过滤规则：递归处理全部文件/目录，排除系统文件/目录" : "过滤规则：递归处理全部文件/目录，排除隐藏或系统文件/目录");
        AppendLog($"忽略子文件夹名称：{FormatConfiguredNames(ignoredFolderNames)}");
        AppendLog($"整目录直接复制：{FormatConfiguredNames(directCopyFolderNames)}");
        AppendLog($"直接复制扩展名：{(directCopyExtensions.Count == 0 ? "无" : string.Join(", ", directCopyExtensions.OrderBy(x => x, StringComparer.OrdinalIgnoreCase)))}");
        AppendLog($"等待时间：{WaitMilliseconds} ms，失败重试次数：{RetryCount}");
        AppendLog($"待处理项数：{workItems.Count}");

        try
        {
            var notepadCopiedCount = 0;
            var directCopiedCount = 0;
            var failures = new List<string>();

            for (var index = 0; index < workItems.Count; index++)
            {
                var workItem = workItems[index];
                var targetPath = Path.Combine(targetRoot, workItem.RelativePath);
                UpdateStatus($"复制中... {index + 1}/{workItems.Count}");

                var result = await ProcessFileWithRetryAsync(workItem, targetPath, directCopyExtensions, WaitMilliseconds);

                if (result.IsSuccess)
                {
                    if (result.UsedNotepad)
                    {
                        notepadCopiedCount += result.ProcessedFileCount;
                        if (result.CopiedText.IsNullOrEmpty()==false)
                        {
                            LogService.LogPreview(result.CopiedText);
                        }
                    }
                    else
                    {
                        directCopiedCount += result.ProcessedFileCount;
                    }
                }

                if (!result.IsSuccess)
                {
                    failures.Add($"{result.RelativePath}：{result.ErrorMessage}");
                }

                ReportFileCompletion(result.RelativePath, result.IsSuccess, result.ErrorMessage, workItems.Count, result.FailureMessages);
            }

            UpdateStatus("汇总中...");
            var summary = BuildSummary(notepadCopiedCount + directCopiedCount, notepadCopiedCount, directCopiedCount, failures.Count);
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

    /// <summary> 使用记事本打开指定文件、全选复制文本并从剪贴板中读取结果。 </summary>
    private static string CopyFileContentWithNotepadCore(string sourcePath, int waitMilliseconds)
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

    /// <summary> 优先通过 UI 自动化定位记事本正文编辑控件。 </summary>
    private static AutomationElement FindEditor(AutomationElement window)
    {
        return window.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Document))
            ?? window.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit));
    }

    /// <summary> 获取记事本编辑控件句柄，必要时回退到窗口类名查找。 </summary>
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

    /// <summary> 递归查找指定父窗口下首个匹配类名的子窗口句柄。 </summary>
    private static nint FindDescendantWindowByClass(nint parentHandle, string className)
    {
        var childHandle = FindWindowEx(parentHandle, nint.Zero, null, null);
        while (childHandle != nint.Zero)
        {
            if (WindowClassMatches(childHandle, className))
            {
                return childHandle;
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

    /// <summary> 判断指定窗口句柄的类名是否与目标类名一致。 </summary>
    private static bool WindowClassMatches(nint windowHandle, string className)
    {
        var classNameBuffer = new StringBuilder(256);
        var copiedLength = GetClassName(windowHandle, classNameBuffer, classNameBuffer.Capacity);
        if (copiedLength <= 0)
        {
            return false;
        }

        return string.Equals(classNameBuffer.ToString(), className, StringComparison.Ordinal);
    }

    /// <summary> 对编辑控件执行全选并复制。 </summary>
    private static void SelectAllAndCopy(nint editorHandle)
    {
        SendMessage(editorHandle, EM_SETSEL, nint.Zero, new nint(-1));
        SendMessage(editorHandle, WM_COPY, nint.Zero, nint.Zero);
    }

    /// <summary> 将文本内容写入目标文件，并确保目标目录已创建。 </summary>
    private static void SaveTextToFile(string targetPath, string text)
    {
        var targetDirectory = Path.GetDirectoryName(targetPath);
        if (!string.IsNullOrWhiteSpace(targetDirectory))
        {
            Directory.CreateDirectory(targetDirectory);
        }

        File.WriteAllText(targetPath, text, utf8BomEncoding);
    }

    /// <summary> 按覆盖模式直接复制单个文件，并确保目标目录已创建。 </summary>
    private static void CopyFileDirect(string sourcePath, string targetPath)
    {
        var targetDirectory = Path.GetDirectoryName(targetPath);
        if (!string.IsNullOrWhiteSpace(targetDirectory))
        {
            Directory.CreateDirectory(targetDirectory);
        }

        File.Copy(sourcePath, targetPath, overwrite: true);
    }

    /// <summary> 根据文件类型或目录策略执行重试式复制，并汇总失败信息。 </summary>
    private async Task<FileProcessResult> ProcessFileWithRetryAsync(CopyWorkItem workItem, string targetPath, HashSet<string> directCopyExtensions, int waitMilliseconds)
    {
        var shouldDirectCopy = workItem.IsDirectCopyFolder || ShouldDirectCopy(workItem.SourcePath, directCopyExtensions);
        var failureMessages = new List<string>();

        for (var attempt = 1; attempt <= RetryCount; attempt++)
        {
            try
            {
                if (workItem.IsDirectCopyFolder)
                {
                    var copiedFileCount = await CopyDirectoryDirectAsync(workItem.SourcePath, targetPath);
                    return new FileProcessResult(workItem.RelativePath, true, false, null, null, copiedFileCount, failureMessages);
                }

                if (shouldDirectCopy)
                {
                    await CopyFileDirectAsync(workItem.SourcePath, targetPath);
                    return new FileProcessResult(workItem.RelativePath, true, false, null, null, 1, failureMessages);
                }

                var copiedText = await automationWorker.CopyAsync(workItem.SourcePath, waitMilliseconds);
                await SaveCopiedContentAsync(targetPath, copiedText);
                return new FileProcessResult(workItem.RelativePath, true, true, copiedText, null, 1, failureMessages);
            }
            catch (Exception ex)
            {
                failureMessages.Add($"第 {attempt} 次失败：{ex.Message}");

                if (attempt >= RetryCount)
                {
                    return new FileProcessResult(workItem.RelativePath, false, !shouldDirectCopy, null, ex.Message, 0, failureMessages);
                }

                AppendLog($"重试 {attempt}/{RetryCount}：{workItem.RelativePath}，原因：{ex.Message}");
                await Task.Delay(waitMilliseconds);
            }
        }

        return new FileProcessResult(workItem.RelativePath, false, !shouldDirectCopy, null, "处理失败", 0, failureMessages);
    }

    /// <summary> 在线程池中异步保存经记事本读取到的文本内容。 </summary>
    private static Task SaveCopiedContentAsync(string targetPath, string copiedText)
    {
        return Task.Run(() => SaveTextToFile(targetPath, copiedText));
    }

    /// <summary> 在线程池中异步直接复制单个文件。 </summary>
    private static Task CopyFileDirectAsync(string sourcePath, string targetPath)
    {
        return Task.Run(() => CopyFileDirect(sourcePath, targetPath));
    }

    /// <summary> 在线程池中异步直接复制整个目录。 </summary>
    private static Task<int> CopyDirectoryDirectAsync(string sourcePath, string targetPath)
    {
        return Task.Run(() => CopyDirectoryDirect(sourcePath, targetPath));
    }

    /// <summary> 构建本次批量处理的汇总结果文本。 </summary>
    private static string BuildSummary(int totalFiles, int notepadCopiedCount, int directCopiedCount, int failedCount)
    {
        return $"批量处理完成：总计 {totalFiles} 个文件，记事本复制成功 {notepadCopiedCount} 个，直接复制 {directCopiedCount} 个，失败 {failedCount} 个。";
    }

    /// <summary> 解析直接复制扩展名配置，并标准化为带点前缀的集合。 </summary>
    private HashSet<string> GetDirectCopyExtensions()
    {
        return DirectCopyExtensions
            .Split('|', StringSplitOptions.RemoveEmptyEntries)
            .Select(value => value.Trim())
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(value => value.StartsWith('.') ? value : $".{value}")
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary> 获取直接整目录复制的文件夹名称集合。 </summary>
    private HashSet<string> GetDirectCopyFolderNames()
    {
        return SplitFolderNames(DirectCopyFolderNames);
    }

    /// <summary> 获取需要忽略的文件夹名称集合。 </summary>
    private HashSet<string> GetIgnoredFolderNames()
    {
        return SplitFolderNames(IgnoredFolderNames);
    }

    /// <summary> 判断当前文件是否应按扩展名直接复制。 </summary>
    private static bool ShouldDirectCopy(string sourcePath, HashSet<string> directCopyExtensions)
    {
        if (directCopyExtensions.Count == 0)
        {
            return false;
        }

        return directCopyExtensions.Contains(Path.GetExtension(sourcePath));
    }

    /// <summary> 枚举源目录下的所有待处理项，并提前标记需要整目录直接复制的目录。 </summary>
    private static IEnumerable<CopyWorkItem> EnumerateCopyWorkItems(string sourceRoot, bool includeHiddenFiles, HashSet<string> ignoredFolderNames, HashSet<string> directCopyFolderNames)
    {
        var pendingDirectories = new Stack<string>();
        pendingDirectories.Push(sourceRoot);

        while (pendingDirectories.Count > 0)
        {
            var currentDirectory = pendingDirectories.Pop();

            foreach (var subDirectory in Directory.EnumerateDirectories(currentDirectory))
            {
                var directoryName = Path.GetFileName(subDirectory);
                if (ShouldSkipDirectory(subDirectory, directoryName, includeHiddenFiles, ignoredFolderNames))
                {
                    continue;
                }

                var relativePath = Path.GetRelativePath(sourceRoot, subDirectory);
                if (ShouldDirectCopyFolder(directoryName, directCopyFolderNames))
                {
                    yield return new CopyWorkItem(subDirectory, relativePath, true);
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

                yield return new CopyWorkItem(filePath, Path.GetRelativePath(sourceRoot, filePath), false);
            }
        }
    }

    /// <summary> 判断目录是否应在遍历阶段被跳过。 </summary>
    private static bool ShouldSkipDirectory(string directoryPath, string directoryName, bool includeHiddenFiles, HashSet<string> ignoredFolderNames)
    {
        if (ignoredFolderNames.Contains(directoryName))
        {
            return true;
        }

        return HasExcludedAttributes(directoryPath, includeHiddenFiles);
    }

    /// <summary> 判断目录名称是否命中整目录直接复制配置。 </summary>
    private static bool ShouldDirectCopyFolder(string directoryName, HashSet<string> directCopyFolderNames)
    {
        return directCopyFolderNames.Contains(directoryName);
    }

    /// <summary> 判断文件是否应在遍历阶段被跳过。 </summary>
    private static bool ShouldSkipFile(string filePath, bool includeHiddenFiles)
    {
        return HasExcludedAttributes(filePath, includeHiddenFiles);
    }

    /// <summary> 判断路径是否包含需要排除的隐藏或系统属性。 </summary>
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

    /// <summary> 将配置中的文件夹名称文本拆分为忽略大小写的集合。 </summary>
    private static HashSet<string> SplitFolderNames(string folderNames)
    {
        return folderNames
            .Split(['|', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Select(value => value.Trim())
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary> 将配置集合格式化为适合日志展示的文本。 </summary>
    private static string FormatConfiguredNames(HashSet<string> values)
    {
        return values.Count == 0 ? "无" : string.Join(" | ", values.OrderBy(value => value, StringComparer.OrdinalIgnoreCase));
    }

    /// <summary> 直接递归复制整个目录并返回实际复制的文件数。 </summary>
    private static int CopyDirectoryDirect(string sourcePath, string targetPath)
    {
        Directory.CreateDirectory(targetPath);

        foreach (var directoryPath in Directory.EnumerateDirectories(sourcePath, "*", SearchOption.AllDirectories))
        {
            var relativeDirectoryPath = Path.GetRelativePath(sourcePath, directoryPath);
            Directory.CreateDirectory(Path.Combine(targetPath, relativeDirectoryPath));
        }

        var copiedFileCount = 0;
        foreach (var filePath in Directory.EnumerateFiles(sourcePath, "*", SearchOption.AllDirectories))
        {
            var relativeFilePath = Path.GetRelativePath(sourcePath, filePath);
            var targetFilePath = Path.Combine(targetPath, relativeFilePath);
            var targetDirectory = Path.GetDirectoryName(targetFilePath);
            if (!string.IsNullOrWhiteSpace(targetDirectory))
            {
                Directory.CreateDirectory(targetDirectory);
            }

            File.Copy(filePath, targetFilePath, overwrite: true);
            copiedFileCount++;
        }

        return copiedFileCount;
    }


    /// <summary> 重置进度条状态和已完成数量。 </summary>
    private void ResetProgress(int totalFiles)
    {
        completedFileCount = 0;
        ProgressMaximum = totalFiles > 0 ? totalFiles : 1;
        ProgressValue = 0;
        ProgressText = $"0/{totalFiles}";
    }

    /// <summary> 记录单个文件完成情况，并同步更新进度与失败日志。 </summary>
    private void ReportFileCompletion(string relativePath, bool isSuccess, string errorMessage, int totalFiles, IReadOnlyList<string> failureMessages)
    {
        completedFileCount++;
        ProgressValue = Math.Min(completedFileCount, totalFiles);
        ProgressText = $"{completedFileCount}/{totalFiles}";

        foreach (var failureMessage in failureMessages)
        {
            AppendFailedLog($"{relativePath} | {failureMessage}");
        }

        if (isSuccess)
        {
            AppendLog($"已完成：{relativePath}");
        }
        else
        {
            AppendLog($"失败：{relativePath}，原因：{errorMessage}");
        }
    }

    /// <summary> 启动耗时统计并开始刷新界面显示。 </summary>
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

    /// <summary> 根据当前秒表值更新耗时文本。 </summary>
    private void UpdateElapsedTime()
    {
        var elapsed = executionStopwatch.Elapsed;
        ElapsedTimeText = $"耗时：{elapsed:hh\\:mm\\:ss}";
    }

    /// <summary> 等待记事本进程进入可交互状态。 </summary>
    private static void WaitForProcessReady(Process process, TimeSpan timeout)
    {
        process.WaitForInputIdle((int)timeout.TotalMilliseconds);
    }

    /// <summary> 轮询等待记事本主窗口句柄出现。 </summary>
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

    /// <summary> 在超时时间内轮询剪贴板文本内容。 </summary>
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

    /// <summary> 平滑关闭记事本进程，必要时强制终止。 </summary>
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

    /// <summary> 更新界面上的当前状态文本。 </summary>
    private void UpdateStatus(string status)
    {
        StatusText = status;
    }

    /// <summary> 追加普通日志并滚动到末尾。 </summary>
    private void AppendLog(string message)
    {
        LogService.LogExcute(message);
        //Console.WriteLine(message);
        //LogText += $"[{DateTime.Now:HH:mm:ss}] {message}{Environment.NewLine}";
        //LogTextBox.ScrollToEnd();
    }

    /// <summary> 追加失败日志并滚动到末尾。 </summary>
    private void AppendFailedLog(string message)
    {
        LogService.LogFailed(message);
        //FailedLogText += $"[{DateTime.Now:HH:mm:ss}] {message}{Environment.NewLine}";
        //FailedLogTextBox.ScrollToEnd();
    }
}