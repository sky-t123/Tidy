using Microsoft.VisualBasic.FileIO;
using Tidy.Core.Execution;

namespace Tidy.App;

/// <summary>The real Windows Recycle Bin. If Windows can't recycle something it asks the user itself.</summary>
public sealed class RecycleBin : IRecycler
{
    public void RecycleDirectory(string path)
    {
        // Shell file operations (and any prompt they show) want an STA thread; callers run on the pool.
        Exception? error = null;
        var t = new Thread(() =>
        {
            try
            {
                FileSystem.DeleteDirectory(path, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin, UICancelOption.DoNothing);
            }
            catch (Exception ex)
            {
                error = ex;
            }
        });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join();
        if (error is not null) throw error;
    }
}
