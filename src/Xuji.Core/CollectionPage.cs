using System.Security.Cryptography;
using System.Text;

namespace Xuji.Core;

public sealed class CollectionPageBusyException():InvalidOperationException("同一账号的合集页正在使用，未执行本次操作。");

public sealed partial class Store {
    // A sync, process-shared lease. No expiry while a legitimate reader is still
    // running; Windows releases ownership on thread/process death. The next
    // reader must always open fresh evidence, not reuse the previous DOM.
    static int PageDelay(int failures)=>Math.Min(60,2<<Math.Clamp(failures,0,5));
    [ThreadStatic] static Dictionary<string,Store>? ownedPages;
    internal T WithCollectionPage<T>(string account,Func<T> work){
        ArgumentException.ThrowIfNullOrWhiteSpace(account);
        var hash=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(account)));
        var name="Local\\"+RuntimePaths.Pipe(db.DataSource)+"-collection-"+hash;
        var held=ownedPages??=new(StringComparer.Ordinal);
        if(held.TryGetValue(name,out var owner)){
            if(owner!=this)throw new CollectionPageBusyException();
            return work();
        }
        using var lease=new Mutex(false,name);
        try{if(!lease.WaitOne(0))throw new CollectionPageBusyException();}
        catch(AbandonedMutexException){/* the previous process died; this thread owns it now */}
        try{held.Add(name,this);return work();}
        finally{held.Remove(name);lease.ReleaseMutex();}
    }
}
