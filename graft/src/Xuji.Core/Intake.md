# src/Xuji.Core/Intake.cs

- IntakeJob · class · L2-L7 — public sealed record IntakeJob(long Id,string Site,string Show,int Season,int Episode,string Source,string Tail,
- First · variable · L5-L5 — public string First=>FirstSeen.ToLocalTime().ToString("MM-dd HH:mm:ss");
- Retry · variable · L6-L6 — public string Retry=>State=="retry"?Due.ToLocalTime().ToString("MM-dd HH:mm:ss"):"—";
- Store · class · L8-L257 — public sealed partial class Store
- InitIntakes · method · L9-L17 — void InitIntakes()=>Exec("""
- Intakes · method · L18-L28 — public List<IntakeJob> Intakes()
- IntakePath · method · L29-L34 — static void IntakePath(string file)
- GapStillOpen · method · L35-L44 — bool GapStillOpen(string site,string show,int season,int episode,bool uploading=false,DiscoveryEpisode? receipt=null)
- AddIntake · method · L45-L46 — public long AddIntake(DiscoveryEpisode item,string source,string tail,bool bind,long? expected=null,ArrivalTicket? ticket=null)=>
- CommitIntake · method · L47-L99 — long CommitIntake(DiscoveryEpisode item,string source,string tail,bool bind,long? expected,
- RetryIntake · method · L100-L114 — public void RetryIntake(long id)
- RecoverIntakes · method · L115-L118 — public void RecoverIntakes()
- IntakeCurrent · method · L119-L119 — bool IntakeCurrent(IntakeJob j)=>ArrivalHold(j)==null&&GapStillOpen(j.Site,j.Show,j.Season,j.Episode,receipt:ReadArrival(j.Id)?.Gap);
- AllowIntakeSubmission · method · L120-L123 — bool AllowIntakeSubmission(long id)
- AllowIntakeRender · method · L124-L128 — bool AllowIntakeRender(long renderId,string show)
- BindReadyIntakes · method · L129-L143 — public void BindReadyIntakes(long? expectedGeneration=null)
- ProcessIntake · method · L144-L256 — public async Task<bool> ProcessIntake(CancellationToken ct,long? expectedGeneration=null)
