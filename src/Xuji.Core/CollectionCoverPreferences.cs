using System.Collections.ObjectModel;
using Microsoft.Data.Sqlite;

namespace Xuji.Core;

public sealed partial class NativeCreator {
    // A targeted read replaces Directory without extending the timestamp of
    // the full sync. Never accept an arbitrary copy as a focused read.
    internal bool IsFocusedCoverDirectory(CreatorDirectory current)=>
        ReferenceEquals(Directory,current)&&verifiedSlice is {} proof&&
        ReferenceEquals(proof.Batch,current)&&proof.Read.Owns(prefetchOwner,Account);
}

public sealed partial class Store {
    internal CreatorDirectory? CollectionCoverBasis(object session,NativeCreator creator){
        if(creator.Account is not {} owner||creator.Directory is not {} current||
           CurrentPublicIndex() is not {} index||!ReferenceEquals(index.Session,session)||index.Uid!=owner.Uid||
           !MainLibrary||!NativeRepairPlan.Complete(current))return null;
        var basis=index.Directory;
        if(ReferenceEquals(basis,current))return basis;
        if(!creator.IsFocusedCoverDirectory(current)||basis.Captured!=current.Captured||
           basis.Seasons.Length!=current.Seasons.Length||!NativeRepairPlan.Complete(basis))return null;
        var active=basis.Seasons.ToDictionary(g=>g.Id);
        return current.Seasons.All(g=>active.TryGetValue(g.Id,out var original)&&original.State==g.State&&
            original.Title==g.Title)?basis:null;
    }

    // The signed-in workspace indexes a successful full sync for this database.
    // A detached snapshot, even with the same IDs, cannot establish its owner.
    bool CurrentCoverDirectory(long uid,CreatorDirectory? directory)=>
        uid is >0 and <=9007199254740991&&directory is {Videos:not null,Seasons:not null}&&
        MainLibrary&&CurrentPublicIndex() is {} active&&active.Uid==uid&&ReferenceEquals(active.Directory,directory);

    internal bool CanSetCollectionCover(long uid,CreatorDirectory? directory,long collection)=>
        collection is >0 and <=9007199254740991&&CurrentCoverDirectory(uid,directory)&&
        NativeRepairPlan.Complete(directory!)&&directory!.Seasons.Any(g=>g.Id==collection&&g.State==0);

    // Do not truncate a corrupt 64-bit value into a valid enum.
    static PostingCoverMode? StoredCoverMode(object? raw)=>
        raw is long value and >=0 and <=3?(PostingCoverMode)value:null;
    static void NoteCoverReadFailure(SqliteException error)=>
        System.Diagnostics.Trace.TraceWarning("合集封面偏好读取失败，沿用本轮设置。SQLite "+error.SqliteErrorCode);

    internal IReadOnlyDictionary<long,PostingCoverMode> CollectionCovers(long uid,CreatorDirectory? directory){
        var empty=ReadOnlyDictionary<long,PostingCoverMode>.Empty;
        if(!CurrentCoverDirectory(uid,directory))return empty;
        try{
            if(!MigrationTable("collection_cover_preferences")||!NativeRepairPlan.Complete(directory!))return empty;
            var allowed=directory!.Seasons.Where(g=>g.State==0).Select(g=>g.Id).ToHashSet();
            var result=new Dictionary<long,PostingCoverMode>();
            using var command=Cmd("SELECT uid,collection,cover FROM collection_cover_preferences WHERE uid=$0",uid);
            using var rows=command.ExecuteReader();
            while(rows.Read()){
                if(rows.GetValue(0) is not long owner||owner!=uid||rows.GetValue(1) is not long id||!allowed.Contains(id))
                    continue;
                if(StoredCoverMode(rows.GetValue(2)) is {} mode)result[id]=mode;
            }
            return CurrentCoverDirectory(uid,directory)?new ReadOnlyDictionary<long,PostingCoverMode>(result):empty;
        }catch(SqliteException error){NoteCoverReadFailure(error);return empty;}
    }

    PostingCoverMode? ReadStoredCover(long uid,long collection){
        if(!MigrationTable("collection_cover_preferences"))return null;
        using var command=Cmd("SELECT cover FROM collection_cover_preferences WHERE uid=$0 AND collection=$1",uid,collection);
        return StoredCoverMode(command.ExecuteScalar());
    }

    // Only the read-only choice of a frame can use this cache. Keep it on the
    // workspace's short-lived reader. Never cache the preference itself, a
    // permission, or the validity of a directory across a sync or account change.
    sealed record CoverLookup(PublicIndex Index,NativeIdentity Owner,CreatorDirectory Current,
        Dictionary<long,(int Position,DirectorySeason Season)> Available);
    CoverLookup? coverLookup;
    internal PostingCoverMode? ReadWorkspaceCover(object session,NativeCreator creator,long collection){
        if(collection is <1 or >9007199254740991||creator.Account is not {} owner||
           creator.Directory is not {} current||CurrentPublicIndex() is not {} index||
           !ReferenceEquals(index.Session,session)||owner.Uid!=index.Uid||!MainLibrary)return null;
        var value=ReadStoredCover(owner.Uid,collection);
        if(value==null)return null;
        var cache=coverLookup;
        if(cache==null||!ReferenceEquals(cache.Index,index)||!ReferenceEquals(cache.Owner,owner)||
           !ReferenceEquals(cache.Current,current)){
            if(CollectionCoverBasis(session,creator)==null)return null;
            var allowed=new Dictionary<long,(int,DirectorySeason)>();
            for(int i=0;i<current.Seasons.Length;i++){
                var season=current.Seasons[i];
                if(season.State==0)allowed[season.Id]=(i,season);
            }
            coverLookup=cache=new(index,owner,current,allowed);
        }
        return cache.Available.TryGetValue(collection,out var group)&&
            ReferenceEquals(current.Seasons[group.Position],group.Season)&&
            ReferenceEquals(CurrentPublicIndex(),index)&&ReferenceEquals(creator.Account,owner)&&
            ReferenceEquals(creator.Directory,current)?value:null;
    }

    internal PostingCoverMode? GetCollectionCover(long uid,CreatorDirectory? directory,long collection){
        if(collection is <1 or >9007199254740991||!CurrentCoverDirectory(uid,directory))return null;
        try{
            var value=ReadStoredCover(uid,collection);
            return value!=null&&CanSetCollectionCover(uid,directory,collection)?value:null;
        }catch(SqliteException error){NoteCoverReadFailure(error);return null;}
    }

    internal PostingCoverMode ResolveCollectionCover(long uid,CreatorDirectory? directory,long collection,PostingCoverMode fallback){
        if(!Enum.IsDefined(fallback))throw new ArgumentOutOfRangeException(nameof(fallback));
        return GetCollectionCover(uid,directory,collection)??fallback;
    }

    // Only the automatic frame preference persists. No posting permissions,
    // selected images, file paths or form fields belong to this setting.
    internal void SetCollectionCover(long uid,CreatorDirectory directory,long collection,PostingCoverMode? mode)=>
        WriteCollectionCover(uid,directory,collection,mode,null,false);
    internal bool TrySetCollectionCover(long uid,CreatorDirectory directory,long collection,PostingCoverMode? mode,PostingCoverMode? expected)=>
        WriteCollectionCover(uid,directory,collection,mode,expected,true);
    bool WriteCollectionCover(long uid,CreatorDirectory directory,long collection,PostingCoverMode? mode,PostingCoverMode? expected,bool compare){
        if(mode is {} choice&&!Enum.IsDefined(choice))throw new ArgumentOutOfRangeException(nameof(mode));
        void Guard(){
            if(!CanSetCollectionCover(uid,directory,collection))
                throw new InvalidOperationException("账号或合集目录已变化，请重新同步后再设置封面取帧。");
        }
        return Atomic(()=>{
            Guard();
            if(compare&&ReadStoredCover(uid,collection)!=expected)return false;
            if(mode is {} value){
                Exec("""
                    CREATE TABLE IF NOT EXISTS collection_cover_preferences(
                        uid INTEGER NOT NULL CHECK(typeof(uid)='integer' AND uid BETWEEN 1 AND 9007199254740991),
                        collection INTEGER NOT NULL CHECK(typeof(collection)='integer' AND collection BETWEEN 1 AND 9007199254740991),
                        cover INTEGER NOT NULL CHECK(typeof(cover)='integer' AND cover BETWEEN 0 AND 3),
                        PRIMARY KEY(uid,collection)) WITHOUT ROWID;
                    """);
                Exec("INSERT OR REPLACE INTO collection_cover_preferences(uid,collection,cover) VALUES($0,$1,$2)",
                    uid,collection,(int)value);
            }else if(MigrationTable("collection_cover_preferences"))
                Exec("DELETE FROM collection_cover_preferences WHERE uid=$0 AND collection=$1",uid,collection);
            Guard();
            return true;
        });
    }
}
