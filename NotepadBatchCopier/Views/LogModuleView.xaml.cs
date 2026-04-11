using NotepadBatchCopier.Services;
using NotepadBatchCopier.ViewModels;
using PropertyChanged;
using System.Collections.ObjectModel;
using TianWeiToolsPro.Common.Commands;
using TianWeiToolsPro.Common.Models;

namespace NotepadBatchCopier.Views;


[AddINotifyPropertyChangedInterface]
public partial class LogModuleView : PageBase
{

    #region 字段

    private readonly LockInfoList infosMap = [];


    #endregion

    #region 属性


    public int TabSelectedIndex { get; set; } = 0;

    public string PreviewText { get; set; }


    public ObservableCollection<string> ExcuteLogs { get; set; } = [];

    public ObservableCollection<string> FailedLogs { get; set; } = [];


    #endregion

    #region 命令


    #endregion

    #region 构造初始化


    public LogModuleView()
    {
        InitializeComponent();
        Init();
        DataContext = this;
    }


    protected override void Init()
    {
        InitFieldsAsync();
        InitProperties();
        InitCommands();
        InitEvents();
    }


    protected override void InitFieldsAsync()
    {
        infosMap.Add(new(AppLogs.ExcuteLogs, ExcuteLogs));
        infosMap.Add(new(AppLogs.FailedLogs, FailedLogs));
    }


    protected override void InitCommands()
    {
        ViewActionExcuteCommand = new DelegateCommand<string>(ViewActionExcute);
    }


    protected override void InitEvents()
    {
        if (ThemeServices.IsDesignMode(this))
        {
            return;
        }
        LogService.SubLogs(OnNewInfoArrived);
    }


    #endregion

    #region 事件

    private void OnNewInfoArrived(LogModel<AppLogs> log)
    {
        if (log.Channel == AppLogs.PreviewText)
        {
            PreviewText = log.Info;
            return;
        }

        var model = infosMap[log.Channel];
        if (model == null)
        {
            return;
        }
        model.AddInfo(log.Info);
    }


    #endregion

    #region 方法实现

    private void ViewActionExcute(string obj)
    {
        switch (obj)
        {
            case "清空信息":
                ClearInfos();
                break;

            default:
                break;
        }
    }


    private void ClearInfos()
    {
        var model = infosMap[TabSelectedIndex];
        model?.ClearInfos();
    }

    #endregion
}
