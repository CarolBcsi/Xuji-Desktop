using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Xuji.Core;

public sealed partial class Store {
    sealed record AssetOrigin(string[] Selected,AssetPreview[] Entries);
    static void RequireOutsideAssets(string source,string output){
        var root=Path.GetFullPath(source).TrimEnd('\\')+"\\";
        AssetRequire(!(Path.GetFullPath(output).TrimEnd('\\')+"\\").StartsWith(root,StringComparison.OrdinalIgnoreCase),
            "所选目录包含软件输出位置，请仅选择独立的素材目录。");
    }

    static string AssetCell(string value){
        var field=value.Replace('\t',' ').Replace('\r',' ').Replace('\n',' ');
        var first=field.Normalize(NormalizationForm.FormKC).FirstOrDefault(c=>
            !char.IsWhiteSpace(c)&&!char.IsControl(c)&&char.GetUnicodeCategory(c)!=UnicodeCategory.Format);
        if(first is '=' or '+' or '-' or '@')field="'"+field;
        return "\""+field.Replace("\"","\"\"")+"\"";
    }

    // Workspace mode must be explicit: choosing a directory in the read-only picker never grants a lease.
    public async Task<string> ExportAssetReport(string folder,string[] selection,bool workspace=false,
        AssetPlan? preview=null,bool undo=false,CancellationToken token=default){
        token.ThrowIfCancellationRequested();
        var output=Path.Combine(Path.GetDirectoryName(Path.GetFullPath(db.DataSource))!,"reports","assets");
        AssetLocal(output);
        AssetRequire(Path.IsPathFullyQualified(folder)&&folder[0] is not ('/' or '\\')&&!folder.AsSpan(2).Contains(':')&&
            new DriveInfo(Path.GetPathRoot(folder)!).DriveType is DriveType.Fixed or DriveType.Removable,"只可盘点本机素材。");
        RequireOutsideAssets(folder,output);
        AssetRequire((workspace||preview==null)&&(!undo||preview!=null),"未打开工作副本或缺少预览。");
        var selected=selection.ToHashSet(StringComparer.Ordinal);
        if(workspace)WorkspaceFiles(folder);
        using var lease=workspace?AssetLock(folder):null;
        var manifest=workspace?WorkspaceFiles(folder):null;
        if(preview!=null){
            AssetRequire(preview.Folder==folder,"预览不属于当前工作副本。");
            if(undo)AssetRequire(JsonSerializer.Serialize(LastAssetBatch(folder))==JsonSerializer.Serialize(preview),"撤销批次已变化，请重新核对。");
            else await RecheckAssetPlan(preview,token);
        }
        var scan=ProtectInventory(await Inventory.Scan(folder,token),token);
        if(preview==null)AssetRequire(selected.IsSubsetOf(scan.Select(x=>x.Name)),"选中的素材已经变化，请重新扫描。");
        string? source=null;
        AssetOrigin? origin=null;
        if(workspace){
            using var cmd=Cmd("SELECT source,snapshot FROM asset_origin WHERE folder=$0",folder);
            using var result=cmd.ExecuteReader();
            if(result.Read()){
                source=result.GetString(0);
                RequireOutsideAssets(source,output);
                origin=JsonSerializer.Deserialize<AssetOrigin>(result.GetString(1))??throw new InvalidDataException("原始盘点数据异常。");
            }
        }

        token.ThrowIfCancellationRequested();
        Directory.CreateDirectory(output);
        AssetLocal(output);
        var path=Path.Combine(output,$"素材清单-{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.csv");
        var stage=path+".partial";
        bool owned=false;
        try{
            using(var file=new FileStream(stage,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                owned=true;
                using var writer=new StreamWriter(file,new UTF8Encoding(true)){NewLine="\r\n"};
                void Line(params string[] fields){
                    token.ThrowIfCancellationRequested();
                    writer.WriteLine(string.Join(',',fields.Select(AssetCell)));
                }
                Line("阶段","目录","批次","批次状态","选择或动作","文件","目标或建议名","逐项状态","恢复来源","恢复原名","保留项","字节","SHA-256（空白未计算）","保护或说明");
                if(origin!=null){
                    var copied=origin.Selected.ToHashSet(StringComparer.Ordinal);
                    foreach(var row in origin.Entries)
                        Line("建立副本时",source!,"","原件只读",copied.Contains(row.Name)?"已核验复制":"未选保留",row.Name,
                            copied.Contains(row.Name)?Path.Combine(folder,row.Name):"",row.Status,"","","",row.Size.ToString(),row.Digest,row.Protection);
                }
                else if(workspace)Line("建立副本时",folder,"","","","","","","","","","","","旧副本未登记原目录清单，不推测未选项。");
                foreach(var row in scan){
                    bool included=preview==null?selected.Contains(row.Name):preview.Rows.Any(x=>(undo?x.Target:x.Name)==row.Name);
                    var note=manifest!=null&&!manifest.ContainsKey(row.Name)?"未登记，保留核实。":"";
                    Line("当前盘点",folder,"",workspace?"工作副本":"原件只读",included?"已选":"未选保留",row.Name,row.Target,row.Status,
                        "","","",row.Size.ToString(),row.Digest,note+row.Protection);
                }
                void Batch(AssetPlan plan,bool isPreview){
                    foreach(var move in plan.Rows){
                        bool rollback=isPreview&&undo;
                        var action=rollback?"撤销":move.Keeper==""?"改名":"隔离";
                        var noMove=move.Status is "未执行" or "已撤销";
                        Line(isPreview?"操作预览":"批次记录",folder,plan.Id,plan.State,action,
                            rollback?move.Target:move.Name,rollback?move.Name:move.Target,
                            rollback&&noMove?"跳过："+move.Status:move.Status,noMove?"":move.Target,noMove?"":move.Name,move.Keeper,
                            move.Size.ToString(),move.Digest,move.Note);
                    }
                }
                if(workspace){
                    using var cmd=Cmd("SELECT id,state,plan FROM asset_batch WHERE folder=$0 ORDER BY seq",folder);
                    using var reader=cmd.ExecuteReader();
                    while(reader.Read()){
                        token.ThrowIfCancellationRequested();
                        var plan=JsonSerializer.Deserialize<AssetPlan>(reader.GetString(2))??throw new InvalidDataException("批次记录异常。");
                        AssetRequire(plan.Folder==folder&&plan.Id==reader.GetString(0)&&plan.State==reader.GetString(1)&&
                            Guid.TryParseExact(plan.Id,"N",out _),"批次身份异常。");
                        Batch(plan,false);
                    }
                }
                if(preview!=null)Batch(preview,true);
            }
            token.ThrowIfCancellationRequested();
            AssetLocal(stage);
            File.Move(stage,path,false);
            return path;
        }catch{
            if(owned){AssetLocal(stage);File.Delete(stage);}
            throw;
        }
    }
}
