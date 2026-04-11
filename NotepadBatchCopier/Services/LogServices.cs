using TianWeiToolsPro.Common.Attributes;
using TianWeiToolsPro.Common.Models;
using TianWeiToolsPro.Service;

namespace NotepadBatchCopier.Services;

public enum AppLogs
{
    [EnumDescription("执行日志")]
    ExcuteLogs,

    [EnumDescription("失败日志")]
    FailedLogs,

    [EnumDescription("预览日志")]
    PreviewText,

    [EnumDescription("错误信息")]
    Error,

    [EnumDescription("异常信息")]
    Exception
}



/// <summary>程序全局日志服务，提供静态日志记录和订阅功能，支持不同类型的日志分类，并可选择是否显示通知框。</summary>
public static class LogService
{

    private static readonly LoggerEx<AppLogs> logger;

    static LogService()
    {
        AppLogs[] chanels = Enum.GetValues<AppLogs>();
        logger = new LoggerEx<AppLogs>(chanels, "AppLogs");
    }


    /// <summary>订阅全局日志流，供界面或调试模块实时接收新增日志。</summary>
    /// <param name="action">接收日志模型的回调。</param>
    public static void SubLogs(Action<LogModel<AppLogs>> action)
    {
        logger.SubLogs(action);
    }

    /// <summary>记录执行日志。</summary>
    public static void LogExcute(string infos)
    {
        logger.Log(AppLogs.ExcuteLogs, infos);
    }


    /// <summary>记录失败日志。</summary>
    public static void LogFailed(string infos)
    {
        logger.Log(AppLogs.FailedLogs, infos);
    }

    /// <summary>记录预览日志。</summary>
    public static void LogPreview(string infos)
    {
        logger.Log(AppLogs.PreviewText, infos);
    }


    /// <summary>记录异常分类日志，并可按需弹出通知框。</summary>
    /// <param name="infos">日志内容。</param>
    /// <param name="isShowNoticeBox">是否同步显示通知框。</param>
    public static void LogException(string infos, bool isShowNoticeBox = false)
    {
        logger.Log(AppLogs.Exception, infos);
        if (isShowNoticeBox)
        {
            NoticeBoxService.ShowInfos(infos);
        }
    }

    /// <summary>记录异常对象内容，并可按需弹出通知框。</summary>
    /// <param name="ex">异常对象。</param>
    /// <param name="isShowNoticeBox">是否同步显示通知框。</param>
    public static void LogException(Exception ex, bool isShowNoticeBox = false)
    {
        logger.Log(AppLogs.Exception, ex.ToString());
        if (isShowNoticeBox)
        {
            NoticeBoxService.ShowInfos(ex.ToString());
        }
    }

    /// <summary>记录附带上下文说明的异常内容，并可按需弹出通知框。</summary>
    /// <param name="infos">异常上下文说明。</param>
    /// <param name="ex">异常对象。</param>
    /// <param name="isShowNoticeBox">是否同步显示通知框。</param>
    public static void LogException(string infos, Exception ex, bool isShowNoticeBox = false)
    {
        logger.Log(AppLogs.Exception, $"{infos}\r\n:{ex}");
        if (isShowNoticeBox)
        {
            NoticeBoxService.ShowInfos(infos);
        }
    }

}
