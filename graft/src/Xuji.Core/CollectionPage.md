# src/Xuji.Core/CollectionPage.cs

- CollectionPageBusyException · class · L6-L6 — public sealed class CollectionPageBusyException():InvalidOperationException("同一账号的合集页正在使用，未执行本次操作。");
- Store · class · L8-L29 — public sealed partial class Store
- PageDelay · method · L12-L12 — static int PageDelay(int failures)=>Math.Min(60,2<<Math.Clamp(failures,0,5));
- WithCollectionPage · method · L14-L28 — internal T WithCollectionPage<T>(string account,Func<T> work)
