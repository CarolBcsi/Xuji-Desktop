"""一次性离线去向核查。仅 Python 标准库。旧目录绝不写入；不执行旧代码。"""
from pathlib import Path
import csv, hashlib, re, collections, sys, os, stat, io
from collections import Counter,defaultdict
if not __debug__:raise RuntimeError('核查必须启用断言')
project=Path(__file__).resolve().parents[1]
legacy=project.parent/'工具'
handoff=legacy/'重构交接'
def linked(p):
    return p.is_symlink() or bool(p.lstat().st_file_attributes & stat.FILE_ATTRIBUTE_REPARSE_POINT)
def read(p):
    if any(linked(x) for x in [p,*p.parents] if x!=project.parent and project.parent in x.parents):
        raise ValueError("禁止重解析路径")
    return p.read_text(encoding="utf-8-sig")
def csvrows(p):return list(csv.DictReader(io.StringIO(read(p))))
index=handoff/'04-源码迁移索引.csv'
source=csvrows(index)
if hashlib.sha256(index.read_bytes()).hexdigest()!='c5846c62e66e9cf9a84ff53511c4a6fc4c29b9cdf099a0218b19a9854b7efa81':
    raise ValueError('索引内容或顺序变化，必须重新审查映射')
board={r['编号']:r for r in csvrows(handoff/'02-开发任务板.csv')}
assert len(board)==47 and set(board)=={r['编号'] for r in csvrows(project/'docs/开发任务板.csv')}
assert set(re.findall(r'^\|(\d\d-\d\d)\|',read(handoff/'01-情景验收矩阵.md'),re.M))==set(board)
assert '_scratch/' in read(handoff/'00-新对话总任务书.md')
# 停机快照只核对标题，不导出业务明细。
with (handoff/'03-停机前快照.txt').open(encoding='utf-8-sig') as f:assert '停机前只读快照' in f.readline()
paths={n:x['相对路径'].replace('\\','/') for n,x in enumerate(source,1)}
assert len(paths)==len(set(paths.values()))==558
roots={p[:2]:p.split('/')[0] for p in paths.values()}
groups="""# 手工绑定固定索引序号；模块名、责任、未结范围都须显式指定，绝不据名称自动判迁移
1-5,58,159-160,484-485|07-45|Review|ReviewPanel|Review|清旧前身份与公开保障判断|删除回执及恢复未验，不迁移直接删除
6-8,89-96,100-101,486|05-30|SeasonAudit|MainWindow.xaml|WorkerReadback|受理后复核公开与成员关系|平台回读及宽限期需实测
9,53-54,107-110,491|04-24|ShortBatch|ShortBatchWindow.xaml|ShortBatch|多集队列与尾段拼接|独立样片非旧工程原片
10-11,73-74,97-99,157-158,364,365,417,505|04-22|Dispatch|DispatchPanel|Dispatch|工序编排与模式隔离|真实入口、优先级和停机全链待验
12,179-180,188-191,196,493-494,507|06-33|PostCheck|PostCheckPanel|PostCheck|稿件表单与草稿核验|实际投稿页与标题回读未开放
13-14,55-57,69-70,102-104,125-126,167-168,198-199,490,495|06-35|ReceiptRecheck|MainWindow.xaml|ReceiptFault|疑账、旧回执修复与回查|未确认只核实，不能凭旧状态直接重投
15,71,356,509-510|05-32|Leases|CollectionPanel|Program|页面归属与互斥|资源租约不能代表真实同页串行
16-17,22-23,33,143-144,147-148|05-28|SeasonRepair|SeasonRepairPanel|SeasonRepair|缺合集判定与回填顺序|未开放建合集或改线上成员
18-21,49-50,149-150,163-164,378|05-29|SeasonRepair|SeasonRepairPanel|SeasonRepair|核对旧绑定、失效及唯一候选|真实重绑与回填待验
24-32,34-37,51-52,332,423-426,483,506|05-30|CollectionReview|CollectionPanel|EpisodeMatrix|成员、重复、缺失及范围|真实成员写回与复读未验
38-48,360,481,489,497-500|05-31|SeasonAudit|MainWindow.xaml|WorkerReadback|比对排序、复核和维护|未运行真实拖动与保存
59-60,113-116,118-124,367|07-39|RevisionQueue|RevisionWindow.xaml|Revision|可修正原因、修订链和确认|演练不替代逐稿实际修订
61-64,501,503|03-19|Arrival|IntakePanel|Arrival|到件合并、证据核对|实际站点到件待验
65,186-187,195,482|06-37|Quota|MainWindow.xaml|Program|限额与下次检查|真实平台频控、恢复时间待验
66,248-249,285,329,355,405,419-421,446,453,465-466,471-473,476-478,514|02-12|PreviewBoundary|CreatorPreview|PreviewBoundary|不移植旧登录、路由和验证处理；仅环境与边界|真实登录由用户操作，遇验证暂停
67-68|07-42|Review|ReviewPanel|ReviewChain|单集终局、弃投计数和恢复|真实历史链待对照
72,152-156,330,370-371,422,469|01-06|EnvironmentCheck|HealthPanel|Program|环境及源健康检查|长传、断网和实际媒体健康待测
75-76,363,459|08-46|Cleanup|CleanupPanel|Cleanup|成片与分片回收准入|生产回收和磁盘实际释放待验
77-80,111-112,127-128,366,464|04-23|RenderReuse|RenderDetails|RenderReuse|成片、来源和重渲染保护|无源补回和旧缓存不可直接继承
81-82,338,350,431,438,447,474,487|03-18|FeedDownload|FeedMonitorPanel|FeedDownload|中断处理与下载落实|仅授权本机夹具，非旧播放器或分片网络实现
83,86-87,434|01-07|Store|BackupPanel|Backup|事务、损坏保护与备份|异常存储与故障注入待补
84-85,88,461-462|04-21|Dispatch|DispatchPanel|Dispatch|准备、计划合并及优先级|旧计划只比对，不能据此自动启动
105-106|04-26|Dispatch|DispatchPanel|Dispatch|渲染占用与退避窗口|实盘额度及长稳待验
117|04-23|RevisionQueue|RevisionWindow.xaml|Revision|修订补源请求|远端补源受授权和到件复核约束
129-132,140-142,165-166,527-539|04-25|MediaEngine|RenderPreferencesPanel|Recipe|Resolve 状态、时间线与编码|仅 FFmpeg 配方演练；Resolve 与硬件未验
133-138,182|07-41|DispatchReview|DispatchPanel|DispatchReview|流量受影响复核及限次|不继承先删旧稿，仍需真实平台核对
139,174-178,193-194,197,202-203,206-208,381-382,502|06-34|Transfer|MainWindow.xaml|LargeTransfer|续传、等待和传输进度|仅离线传输，真实文件选择与续传未验
145-146|06-33|SourceCover|PostCheckPanel|SourceCover|封面来源核对|正片取帧不能替代合集封面操作
151,339,368,432,467|02-09|Library|LibraryPanel|PermissionMatrix|追踪下载上传三开与规则|替代原单项授权，不能自动继承已开状态
161-162|07-39|DraftStore|PostCheckPanel|DraftStore|简介元数据编辑|单稿草稿不等于批量清简介，待补
169-171,324-326,418,488,492|05-27|CaptureDesk|CapturePanel|CaptureDesk|档案分页与完整性|本地导入非实际分页采集
172-173,181,183,185,192,200-201|06-35|SubmissionJournal|MainWindow.xaml|ReceiptFault|提交意图和结果核账|模拟受理不能替代真实回执
204-205,328,335,429,504|06-36|ReceiptSummary|ReceiptSummaryPanel|ReceiptSummary|可见与受理区分、按日统计|实际账号状态与跨日待验
321,327,375-377,415,479|08-47|Continuity|ContinuityPanel|Continuity|运行采样、退出和故障交接|不执行旧演练；真实长稳另验
322-323,358,411-412,454-455|02-13|TitleLearning|TitleHistoryPanel|TitleLearning|别名学习与改名核对|真实名称冲突仍需人工核对
331,333-334,336,357,388-393,407-408,427-428,436,458|01-03|RuntimePaths|MainWindow.xaml|Program|控制台改独立 WPF 与 Worker|替代旧网页面板，干净用户托盘待验
337,340,342-343,433|03-18|DownloadWait|DownloadWaitPanel|DownloadWait|下载队列、等待与复检|联网超时、断续实测未验
341,349,413-414|03-15|EpisodeWork|EpisodePanel|EpisodeWork|本地、远端、公开和成员差异|离线档案不能证明当前实况
344,351,394,449|02-09|MigrationStore|MigrationPanel|Migration|旧名单与番库规则交叉核对|以独立副本为准，拒绝自动提权
345-348,435,440|02-10|CatalogWatch|CatalogWatchPanel|CatalogWatch|快线与主扫描去重|目录监测非真实站点并发
352,450|03-16|Inventory|InventoryPanel|InventoryNames|版本和季集身份|仅验证本机夹具
353-354|08-47|Continuity|EventLogPanel|Continuity|运行日志与轮转|事件浏览不等于自动轮转
359,456|03-19|Intake|IntakePanel|Intake|新集接收与入库|真实来源和异步交接待验
361,383,406,410,496|01-04|ScopePause|MainWindow.xaml|StartFence|进程停止与代次保护|生产子进程和迟到回调待验
362,379-380,384-387,416,470,508,515|01-06|RecoverySchedule|HomePanel|Program|进程租约、活性和退避|替代多守护，不恢复旧启动器
369,468|04-21|DispatchReview|DispatchPanel|DispatchReview|运行配置与补档清零条件|仅离线证据，真实额度和档案须核对
372-374,475|02-11|CatalogProbe|CatalogWatchPanel|CatalogProbe|目录与异常响应区分|原站点结构未获验证
404,409|01-02|RuntimePaths|MainWindow.xaml|StartFence|启动入口和独占控制|不复制启动脚本
437,441-445,480,516|02-08|Discovery|DiscoveryPanel|Discovery|目录发现、详情、周表与匹配|站点真实结构、过滤规则待验
439|03-17|FullIntake|EpisodePanel|FullIntake|整部补全授权和分批收件|缺集补全真实落盘待验
451-452|08-47|Continuity|EventLogPanel|Continuity|日志轮换和留存|需补轮转与脱敏导出
512-513|02-14|MaterialAudit|MaterialAuditWindow.xaml|MaterialAudit|误下载来源核对与关闭权限|不继承清扫，逐文件待确认
519-526|03-20|AssetWorkspace|InventoryPanel|AssetWorkspace|素材盘点、改名和重复隔离|不直接删除原件，仅工作副本可撤销
511|06-34|Transfer|MainWindow.xaml|LargeTransfer|传输状态与进度|离线字节验证非真实上传
184,209-247,250-284,286-320,395-403,430,448,457,460,463,517-518,540-558|08-47|MigrationStore|MigrationPanel|Migration|历史存档、旧补丁或页面快照|仅取证，禁止作为应用依赖"""
additional="""# 按指定文件名关联索引序号；业务数据不读取内容
01 31 audit_collections.mjs bili_collection_audit.mjs audit_result.json collection_gap_report.json
01 170 bili_titles.mjs collections_titles.json .archive_snapshot_cache.json
01 10 finish_all.sh upload_supervisor.sh
01 88 gen_plan.mjs plan.json
01 127 retry_render.sh requeue_render_report.json
01 57 .dead_receipt_tick.json legacy_receipt_backfill.json
01 67 anime_giveup.json episode_giveup.json
01 120 rightsholder_takedown_report.json
02 512 untracked_sweep.json
01 4 archive_delete_ledger.json archive_delete_ledger.quarantined.json stale_archive_delete.json
01 120 bili_not_pubed.json bili_resubmit.log.jsonl replacement_reason_cache.json replacement_scan.json replacement_apply.json replacement_chain_last_run.json
01 13 blocked_recover.json requeue_report.json
01 16 collection_backfill.json season_ensure.json
01 20 collection_binding_apply.json collection_rebuild.json
01 26 collection_duplicate_apply.json collections_audit.json
01 44 collection_order_maintenance.json collection_order_maintenance_last_run.json collection_order_maintenance_attempts/
01 84 preparation_last_run.json
01 344 pipeline_state.json
01 103 reconcile_stuck_journal_report.json
01 111 render_reconcile.json
01 117 replacement_download_requests.json
01 135 restricted_delete.json restricted_redo.json
01 145 season_cover_batch.json
01 154 source_integrity_report.json
01 75 output_cleanup_report.json
01 177 upload_continuation.json
01 172 upload_attempts/ upload_attempts_replacement/
01 91 post_upload_attempts/
01 186 upload_throttle.json
02 406 restart_console_stop.sh
02 411 .alias_tick.json alias_map.json .name_sync_tick.json
02 444 .detail_cache.json monitor_progress.json monitor_state.json fsdm_catalog.json full_catalog.json week.json fullscan_report.json fsdm_match.json fsdm_index.json 过滤词.json
02 435 fastlane_cursor.json fastlane_progress.json fastlane_state.json
02 456 .new_episode_intake.json
02 459 .parts_cleanup.json
02 469 .self_check_last.json health.json
02 170 archives_attempt.json bili_down.json
02 415 autonomy_history.jsonl soak_state.json log_rotation_state.json
02 425 collection_episodes.json collection_episodes_attempt.json
02 433 dl_state.json download_failures.jsonl
02 344 monitor_map.json upload_rules.json 下载名单.json 下载名单_整部补全.json
02 95 post_upload_verification.json publication_verification.json
02 461 preparation_state.json 上传计划_待补.json 上传计划_新增.json 去重键.json
02 468 runtime_settings.json
02 515 autonomy_state.json supervisor_state.json watchdog_state.json .watchdog-evidence.json .watchdog-rearm.json .watchdog-render.json .watchdog-reconcile.json console_jobs.json .followup_tick.json
03 521 dup_report.txt name_report.txt 命名统一报告.txt
04 527 ffmpeg_preset_probe.xml/FFmpeg_NVENC_8bit_420.xml"""

plan={}
for line in groups.splitlines()[1:]:
    numbers,scene,core,desk,test,role,gap=line.split('|')
    assert scene in board
    c='src/Xuji.Core/'+core+'.cs'
    d='src/Xuji.Desktop/'+desk+'.cs'
    t='tests/Xuji.Tests/'+test+('' if test in ['Program','LargeTransfer'] else 'Tests')+'.cs'
    body=read(project/c)
    methods=dict.fromkeys(re.findall(r'public (?:static |async |sealed |override |partial )*[^ =\n]+ (\w+)\(',body))
    def evidence(path):
        text=read(project/path)
        # Only write actual matching method spellings, not a type-inferred call chain.
        for method in methods:
            if method in ('Dispose','Run','GetType','Name','Check','Read','Write','Generate','Inspect','Create','Show','Start','Stop','Verify','Preview','Load','Save','Close'):continue
            m=re.search(r'\b'+method+r'\s*\(',text)
            if m:return path+' · '+method
        return path+'（关联入口，未匹配直接调用）'
    target=(scene,role,c,evidence(d),evidence(t),gap)
    for part in numbers.split(','):
        nums=[int(x) for x in part.split('-')]
        for n in range(nums[0],nums[-1]+1):
            assert n not in plan,n
            plan[n]=target
assert set(plan)==set(paths)
assert all((project/f).is_file() for f in ['src/Xuji.Worker/Program.cs','tests/Xuji.UiTests/Program.cs'])
extras={}
for line in additional.splitlines()[1:]:
    root,n,*names=line.split()
    for name in names:
        p=roots[root]+'/'+name
        assert p not in extras and p not in paths.values()
        extras[p]=int(n)
# 固定范围的纯元数据遍历。绝不进入旧账号、缓存、备份或浏览器数据子树。
for p in [legacy,handoff]:
    if linked(p):raise ValueError('根目录不可为链接')
private=re.compile(r'cookie|browser|credential|passport|password|secret|session|token|login|router|profile|geetest|captcha|proxy|proxies|^cdp|^gt[.]|cache$|(^|_)edge|webview|账号|用户数据|登录|密钥|验证|浏览器',re.I)
indexed=set(paths.values())
script={'.ps1','.psm1','.bat','.cmd','.exe','.dll','.cs','.cjs','.js','.ts','.mjs','.sh','.py','.pyw','.vbs','.jsx','.php','.lua','.sql','.html','.css','.xml','.jsonc','.json5','.ini','.cfg','.config','.toml','.yaml','.yml','.env','.reg',''}
seen=set()
omitted=Counter()
other=Counter()
tries={}
unmapped=[]
scratch=Counter()
def walk(p):
    for item in sorted(p.iterdir()):
        rel=item.relative_to(legacy).as_posix()
        if linked(item):omitted['重解析点']+=1;continue
        if item.is_dir():
            if rel+'/' in extras:
                tries[rel+'/']=sum(1 for x in item.iterdir() if not linked(x) and x.is_file() and x.suffix=='.json')
                continue
            if private.search(item.name) or item.name.startswith(('backups','.season-covers')) or item.name in ['cache','重构交接']:
                omitted['隔离目录']+=1;continue
            if p==legacy and item.name not in ['_scratch',*roots.values()]:
                raise ValueError('新增顶级目录须人工核查')
            walk(item)
            continue
        seen.add(rel)
        ext=item.suffix.lower()
        if rel in indexed or rel in extras:continue
        if '/acceptance/' in rel and (ext in ('.json','.part','.mp4') or item.name.endswith('.mp4.part.ts')):
            other['验收夹具（不迁移）']+=1;continue
        if rel.startswith('_scratch/'):
            scratch['脚本或无扩展名' if ext in script else '其他']+=1;continue
        if private.search(item.name) or item.name.startswith(('gateway_','site_','wan_watch')):
            omitted['独立网络或敏感文件（不列名）']+=1;continue
        if ext in script:
            if rel.startswith(roots['05']+'/') and ext=='.mjs':extras[rel]=540
            else:unmapped.append(rel)
        elif ext in ('.json','.jsonl') and rel.count('/')==1:
            if item.name in ['collections_audit.backup.json','supervisor_state.bak-test.json']:
                extras[rel]=184
            else:unmapped.append(rel)
        elif '.bak' in item.name or '.before' in item.name or ext in ['.lock','.tmp','.pid','.ping']:
            other['备份、临时文件和遗留进程状态']+=1
        else:other['废弃阶段清单' if item.name=='_manifest.json' else ext]+=1
walk(legacy)
for f in extras:assert f in tries or f in seen,f
# 静态核对仅涉及按初始序号显式允许的业务源码。禁止导入、解析旧配置值或跟踪外链。
def archived(n):return n==184 or 209<=n<=320 or 395<=n<=403 or n in (430,448,457,460,463,517,518) or n>=540
def content_ok(n,p):
    if archived(n) or private.search(Path(p).name):return False
    if plan[n][0]=='02-12' or n in (15,71,81,82,350,356,372,373,418,424,438,447,474,509,510):return False
    if 480<=n<=507 or (n in (389,390,393)):return False
    return Path(p).suffix in ('.cjs','.py','.mjs','.sh','.ps1') and not p.endswith('.test.cjs')
scripts={}
refs=defaultdict(set)
calls=defaultdict(set)
from posixpath import normpath,dirname
for p,n in [*((s,i) for i,s in paths.items()),*extras.items()]:
    if p not in seen or not content_ok(n,p):continue
    text=read(legacy/p)
    functions=list(dict.fromkeys(re.findall(r'\b(?:function|def)\s+([A-Za-z_][A-Za-z_0-9]{1,55})\s*\(',text)))
    functions=[w for w in functions if not private.search(w)]
    uses=list(dict.fromkeys(re.findall(r'\b(Get\w+|Set\w+|AddRenderJob|StartRendering|renameSync|unlinkSync|writeFileSync|readdirSync|statSync|readFileSync|existsSync|execFileSync|spawn|spawnSync|createHash)\s*\(',text)))
    uses=[z for z in uses if not private.search(z)]
    scripts[p]=str(text.count('\n')+1)+' 行 · '+(' / '.join(functions[:5]) or '无命名函数锚点')+('；调用 '+','.join(uses[:4]) if uses else '')
    for name in re.findall(r"""(?:require\s*\(\s*|from\s+)['"](\.[^'"]+)['"]""",text):
        dest=normpath(dirname(p)+'/'+name)
        if dest in indexed and not private.search(dest):calls[dest].add(Path(p).name)
    for name in re.findall(r"""[\w.-]+\.jsonl?\b""",text):
        if not private.search(name):refs[name].add(Path(p).name)
rows=[]
def brief(items):return '、'.join(sorted(items)[:5]) or '无静态命中'
def add(number,p,kind,status,basis,n):
    scene,role,c,d,t,gap=plan[n]
    if status=='不适用':
        c=d=t='—'
        gap='不作为生产输入，保留旧文件且不执行；相关功能另查正式实现'
    if p in scripts:basis=scripts[p]+'；静态引用方：'+brief(calls.get(p,()))
    elif p in tries:basis=f'仅目录计数：{tries[p]} 个 JSON，未读取内容'
    elif kind=='业务数据/配置':basis='仅文件名；静态同名引用：'+brief(refs[Path(p).name])
    if status=='不适用':role='不引入运行时'
    rows.append(dict(索引序号=number,相对路径=p,类型=kind,存在核对=('已列名' if p in seen or p in tries else '隔离或缺失，未探入'),旧侧依据=basis,
        场景=scene+' '+board[scene]['场景'],责任=role,去向判定=status,核心定位=c,桌面定位=d,测试定位=t,限制或待补=gap))
for n,p in paths.items():
    test=p.endswith('.test.cjs') or n in (109,321) or 480<=n<=507
    if archived(n):
        add(n,p,'归档/样本','不适用','任务书 §5：存档、实验脚本或静态页面，不作生产依赖',n)
    elif test:
        add(n,p,'旧测试/检查工具','替代范围待核','只核对索引和文件名；新测试按场景定位，非一一等价',n)
    elif plan[n][0]=='02-12':
        add(n,p,'登录/访问边界','不适用','任务书 §4：不沿用旧浏览器、验证或网关路径',n)
    else:
        partial=n in [15,71,117,129,130,131,132,140,141,142,145,146,161,165,166,351,438,447,451,474,509] or 527<=n<=539
        add(n,p,'业务源码/入口','待补' if partial else '替代（部分）','文件名与任务书映射，未打开内容',n)
ledger=read(project/'src/Xuji.Core/MigrationLedger.cs')
assert 'ReadLedger(root,aliases,token)' in read(project/'src/Xuji.Core/MigrationSource.cs').replace(' ','')
ledgerNames=set(re.findall(r'Load\((?:Pipeline|Monitor),\s*"([^"]+)"',ledger))
ledgerNames.update(Path(x).name for x in tries if '"'+Path(x).name+'"' in ledger)
for p,n in sorted(extras.items()):
    if archived(n):add('',p,'索引外历史/备份','不适用','任务书 §5：仅取证，不接入',n)
    elif p in scripts:add('',p,'索引外业务源码','替代（部分）','静态核对',n)
    else:
        name=Path(p).name
        migrated=name in ('monitor_map.json','下载名单.json','下载名单_整部补全.json','upload_rules.json','pipeline_state.json')
        state='迁移（受限字段）' if migrated else '迁移（只读证据）' if name in ledgerNames else '待补'
        if n==515:state='不适用'
        add('',p,'业务数据/配置',state,'仅核文件名',n)
        if name=='rightsholder_takedown_report.json':
            rows[-1].update(责任='权利原因待人工核对',核心定位='src/Xuji.Core/Review.cs · RequiresManual',桌面定位='src/Xuji.Desktop/ReviewPanel.cs',测试定位='tests/Xuji.Tests/ReviewTests.cs（关联规则）',限制或待补='权利情况不得按可修改理由自动重投；原始报告另核')
        elif migrated:rows[-1]['限制或待补']='MigrationSource.cs 限定字段，旧历史只读报告；非完整业务恢复'
        elif state=='迁移（只读证据）':
            rows[-1].update(限制或待补='MigrationLedger.ReadLedger 接收历史证据，不恢复执行；副本对数另验',
                核心定位='src/Xuji.Core/MigrationLedger.cs',桌面定位='src/Xuji.Desktop/MigrationPanel.cs · PreviewMigration',
                测试定位='tests/Xuji.Tests/LedgerMigrationTests.cs · Run（扩展账夹具）')
        elif state=='待补':rows[-1]['限制或待补']='对照接收方，字段、冲突、孤儿及重复导入另核；'+plan[n][-1]
for p in sorted(unmapped):
    add('',p,'索引外待查','待补','仅文件名，未确认直接调用',344)
    rows[-1].update(责任='归属待核',核心定位='—',桌面定位='—',测试定位='—',场景='08-47 异常、交接与验收',限制或待补='名称不足以确认用途，保留不导入')
assert len(set(x['相对路径'] for x in rows))==len(rows)
assert len([x for x in rows if x['索引序号']])==558
buf=io.StringIO(newline='')
out=csv.DictWriter(buf,rows[0].keys(),quoting=csv.QUOTE_ALL)
out.writeheader();out.writerows(rows)
body=buf.getvalue().encode('utf-8-sig')
assert (project/'tests/Xuji.Tests/LedgerMigrationTests.cs').is_file()
assert all(len(x['限制或待补'])>3 and x['去向判定'] for x in rows)
for root in [project/'docs',project/'scripts',project]:
    if linked(root):raise ValueError('新端路径不可为重解析点')
report=project/'docs/第36轮源码去向.csv'
if '--write' in sys.argv:
    if report.is_symlink() or report.exists() and linked(report):raise ValueError('不可写入链接')
    report.write_bytes(body)
if report.read_bytes()!=body:raise ValueError("去向清单与当前源文件不一致，检查差异后再生成")
print('PASS 索引唯一映射 558，父场景 47 个编号一致；清单总行数',len(rows))
print('PASS SHA256',hashlib.sha256(body).hexdigest())
print('清单分组',dict(Counter(x['类型'] for x in rows)))
print('去向分组',dict(Counter(x['去向判定'] for x in rows)))
print('存在核对',dict(Counter(x['存在核对'] for x in rows)))
print('静态提取',len(scripts),'单元；有直接引用方的单元',len(set(calls)&set(scripts)))
print('尝试目录',tries)
print('临时实验（不逐文件列名）',dict(scratch))
print('不探入',dict(omitted))
print('未逐行列出非代码',dict(other))
print('未确认用途仅作待查的文件数',len(unmapped))

