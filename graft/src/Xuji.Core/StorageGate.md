# src/Xuji.Core/StorageGate.cs

- Store · class · L6-L156 — public sealed partial class Store
- Raw · method · L11-L15 — static object? Raw(SqliteConnection connection,string sql)
- ValidateControl · method · L17-L24 — static void ValidateControl(SqliteConnection connection)
- ValidateExisting · method · L26-L40 — static void ValidateExisting(SqliteConnection connection,bool pooled=false)
- WriteSpace · method · L42-L49 — static void WriteSpace(string path)
- RecordStorageFault · method · L51-L60 — static void RecordStorageFault(string path,string reason)
- Store · method · L62-L62 — internal Store(string path,bool pooling){db=OpenStore(path,pooling);}
- FreezeTrial · method · L63-L66 — internal void FreezeTrial()
- OpenStore · method · L67-L115 — static SqliteConnection OpenStore(string path,bool pooling=true)
- StoreCommand · class · L119-L143 — sealed class StoreCommand(SqliteConnection connection,SqliteCommand command):IDisposable
- Run · method · L120-L138 — T Run<T>(Func<T> execute)
- ExecuteReader · method · L139-L139 — public SqliteDataReader ExecuteReader()=>Run(command.ExecuteReader);
- ExecuteScalar · method · L140-L140 — public object? ExecuteScalar()=>Run(command.ExecuteScalar);
- ExecuteNonQuery · method · L141-L141 — public int ExecuteNonQuery()=>Run(command.ExecuteNonQuery);
- Dispose · method · L142-L142 — public void Dispose()=>command.Dispose();
- StorageReport · method · L145-L155 — public static string StorageReport(string file)
