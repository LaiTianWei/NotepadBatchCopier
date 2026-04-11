using NotepadBatchCopier.Services;

namespace NotepadBatchCopier.ViewModels;

internal class LockInfoList : List<InfosWithLockModel>
{

    public InfosWithLockModel this[AppLogs logType] => this.FirstOrDefault(x => x.LogType == logType);
}