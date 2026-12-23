# src/Xuji.Core/AssetReport.cs

- Store · class · L7-L117 — public sealed partial class Store
- AssetOrigin · class · L8-L8 — sealed record AssetOrigin(string[] Selected,AssetPreview[] Entries);
- RequireOutsideAssets · method · L9-L13 — static void RequireOutsideAssets(string source,string output)
- AssetCell · method · L15-L21 — static string AssetCell(string value)
- ExportAssetReport · method · L24-L116 — public async Task<string> ExportAssetReport(string folder,string[] selection,bool workspace=false,
