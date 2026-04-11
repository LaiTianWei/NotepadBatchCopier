using PropertyChanged;
using System.Windows;
using System.Windows.Controls;
using TianWeiToolsPro.Common.Commands;

namespace NotepadBatchCopier.Views;

[AddINotifyPropertyChangedInterface]
public class PageBase : UserControl
{
    #region 字段


    #endregion

    #region 属性



    public string Title
    {
        get { return (string)GetValue(TitleProperty); }
        set { SetValue(TitleProperty, value); }
    }

    // Using a DependencyProperty as the backing store for Title.  This enables animation, styling, binding, etc...
    public static readonly DependencyProperty TitleProperty =
        DependencyProperty.Register("Title", typeof(string), typeof(PageBase));



    #endregion

    #region 命令

    public DelegateCommand<string> ViewActionExcuteCommand { get; set; }

    public int SelectedIndex { get; set; }

    #endregion

    #region 构造初始化

    #endregion

    #region 方法

    protected virtual void Init()
    {
        InitFieldsAsync();
        InitProperties();
        InitCommands();
        InitEvents();
    }


    protected virtual void InitFieldsAsync()
    {

    }

    protected virtual void InitProperties()
    {

    }

    protected virtual void InitCommands()
    {

    }

    protected virtual void InitEvents()
    {

    }

    #endregion

}
