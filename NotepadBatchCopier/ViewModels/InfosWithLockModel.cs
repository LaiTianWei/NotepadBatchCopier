using NotepadBatchCopier.Services;
using System.Collections.ObjectModel;
using System.Windows.Data;

namespace NotepadBatchCopier.ViewModels;

internal class InfosWithLockModel
{

    private readonly object infoLock = new();

    public AppLogs LogType { get; set; }
    public ObservableCollection<string> Infos { get; set; }

    public int BufferedCount { get; private set; }

    public InfosWithLockModel(AppLogs logType, ObservableCollection<string> infos, int bufferedCount = 256)
    {
        LogType = logType;
        Infos = infos;
        BindingOperations.EnableCollectionSynchronization(Infos, infoLock);
        BufferedCount = bufferedCount;
    }

    public void ClearInfos()
    {
        lock (infoLock)
        {
            Infos.Clear();
        }
    }

    public void AddInfo(string info)
    {
        lock (infoLock)
        {
            if (Infos.Count >= BufferedCount)
            {
                Infos.Clear();
            }
            Infos.Add(info);
        }
    }

    public void RemoveInfo(string info)
    {
        lock (infoLock)
        {
            Infos.Remove(info);
        }
    }
}
