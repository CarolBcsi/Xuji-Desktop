"""Independent, read-only audit of the allowlisted rehearsal copy. Never opens a live profile."""
import csv, json, sqlite3, hashlib, sys, re
from collections import Counter
from decimal import Decimal
from pathlib import Path

def require(ok, label):
    if not ok:
        raise RuntimeError(label)
    print('PASS '+label)

def run(name):
    if not re.fullmatch(r'migration-[0-9a-f]{32}', name):
        raise ValueError("Use the generated snapshot directory name")
    root=Path(__file__).resolve().parents[1]/'private-backup'/name
    def inside(path):
        if not path.is_relative_to(root) or any(p.is_symlink() or p.is_junction() for p in [path,*path.parents]):
            raise ValueError('Not an isolated file')
        return path
    sources=root/'input'
    p=sources/'01-B站投稿流水线'
    m=sources/'02-追番监控'
    with inside(root/'sha256.csv').open(encoding='utf-8-sig') as f:
        manifest={inside(sources/r['File']):r['SHA256'] for r in csv.DictReader(f)}
    used=set()
    def read(path):
        if path not in manifest:
            raise ValueError('Unknown input')
        raw=inside(path).read_bytes()
        if hashlib.sha256(raw).hexdigest().upper()!=manifest[path]:
            raise ValueError('Snapshot mismatch')
        used.add(path)
        return json.loads(raw.decode('utf-8-sig'))
    pipeline=read(p/'pipeline_state.json')
    shows=read(m/'monitor_map.json')['items']
    for f in ['下载名单','下载名单_整部补全','upload_rules']:
        read(m/(f+'.json'))
    order=read(p/'collection_order_maintenance.json')['collections']
    collection=read(m/'collection_episodes.json')
    receipts=read(m/'bili_down.json')
    plan=read(p/'plan.json')
    binding=read(p/'collection_binding_apply.json')
    expected={'排序':len(order),'合集快照':len(collection['collections']),'合集分集':sum(len(r['episodes']) for r in collection['collections']),
       '合集异常':len(collection['errors']),'稿件快照':len(receipts['items']),'稿件分页':len(receipts['pages']),
       '计划':len(plan['plan']),'计划番':len(plan['rows']),'绑定':len(binding['rows']),'绑定变更':len(binding['appliedRows']),
       '历史处置':len(pipeline['resolved']),'周表':sum(len(r['items']) for r in read(m/'week.json')['week'])}
    for kind,folder,stem,key in [
        ('删稿',p,'archive_delete_ledger','deleted'),('删稿隔离',p,'archive_delete_ledger.quarantined','rows'),
        ('回填',p,'collection_backfill','results'),('弃番',p,'anime_giveup','anime'),('弃集',p,'episode_giveup','episodes'),
        ('成片清理',p,'output_cleanup_report','rows'),('快线',m,'fastlane_state','rows'),('监测',m,'monitor_state','items'),
        ('补档处理',p,'replacement_apply','rows'),('补档审核',p,'replacement_scan','rows'),
        ('审核',m,'publication_verification','rows'),('补源请求',p,'replacement_download_requests','requests')]:
        expected[kind]=len(read(folder/(stem+'.json'))[key])
    for kind,folder,stem in [('分片清理',m,'.parts_cleanup'),('续传',p,'upload_continuation'),('限额',p,'upload_throttle')]:
        expected[kind]=int(isinstance(read(folder/(stem+'.json')),dict))
    attempts={}
    for kind,folder in [('投稿尝试','upload_attempts'),('替换尝试','upload_attempts_replacement'),('入集尝试','post_upload_attempts'),('排序尝试','collection_order_maintenance_attempts')]:
        files=list(inside(p/folder).glob('*.json'))
        expected[kind]=len(files)
        for file in files:
            row=read(file)
            key=hashlib.sha256(file.name.encode()).hexdigest().upper()[:12]
            attempts[kind,key]=row
    require(used==set(manifest),f'all {len(used)} manifest files independently hashed and parsed')
    db=sqlite3.connect(inside(root/'output/sandbox.db').as_uri()+'?mode=ro',uri=True)
    db.execute('pragma query_only=on')
    require(db.execute('pragma integrity_check').fetchone()==('ok',),'snapshot SQLite integrity')
    require({str(r['id']) for r in shows}=={r[0] for r in db.execute('select id from shows')},'all library IDs agree')
    history={idx:(show,ep) for idx,show,ep in db.execute('select idx,show_id,episode from migration_history')}
    require(set(history)=={r['idx'] for r in pipeline['items']},'all pipeline indices agree')
    diff=json.loads(inside(root/'output/diff.private.json').read_text(encoding='utf-8-sig'))
    require({c['Kind']:c['Source'] for c in diff['Ledgers']}==expected,'independent source counts match report including empty collections')
    actual=Counter()
    unresolved=Counter()
    audit=[]
    ids={season:show for season,show in db.execute("select season,id from shows where season<>''")}
    for kind,key,detail,source,digest,orphan in db.execute('select kind,key,detail,source,digest,orphan from migration_ledger order by kind,key'):
        actual[kind]+=1
        if '待核实' not in detail or not re.fullmatch('[0-9A-F]{64}',digest):
            raise RuntimeError('Missing isolation or evidence hash')
        if kind in ('投稿尝试','替换尝试','入集尝试','排序尝试'):
            row=attempts.pop((kind,key))
            if row['status'] not in detail:
                raise RuntimeError('Attempt status mismatch')
        if not orphan:
            continue
        idx=re.search(r'流水 (\d+)',detail)
        season=re.search(r'合集 (\d+)',detail)
        ep=re.search(r'集 ([0-9.]+)(?: · |$)',detail.replace('合集 ',''))
        link=history.get(int(idx[1])) if idx else None
        if idx and not link: reason='流水索引不在当前表'
        elif link and ep and link[1] and Decimal(link[1])!=Decimal(ep[1]):reason='索引所指集号不同'
        elif season and season[1] not in ids:reason='合集无唯一现行绑定'
        elif link and season and ids[season[1]]!=link[0]:reason='流水与合集归属不一致'
        else:reason='名称或身份仍需人工核对'
        unresolved[reason]+=1
        audit.append({'类别':kind,'条目键':key,'证据位置':source,'首个差异':reason,'状态':'待核实','摘要':digest})
    db.close()
    require(not attempts,'all attempt file identifiers and recorded outcomes accounted for')
    require(actual==Counter(expected),f'{len(expected)} categories and {sum(actual.values())} archived rows match independently')
    require(len(audit)==diff['Orphans']==sum(x['Orphans'] for x in diff['Ledgers']),'each orphan has an isolated row and report entry')
    print('REVIEW',len(audit),dict(unresolved))
    if audit:
        output=inside(root/'output/orphans.private.csv')
        if not output.exists():
            with output.open('x',encoding='utf-8-sig',newline='') as stream:
                writer=csv.DictWriter(stream,fieldnames=list(audit[0]))
                writer.writeheader();writer.writerows(audit)
        with output.open(encoding='utf-8-sig') as stream:
            require(list(csv.DictReader(stream))==audit,'reproducible private orphan index, no full records in public log')

if __name__=='__main__':
    run(sys.argv[1])
