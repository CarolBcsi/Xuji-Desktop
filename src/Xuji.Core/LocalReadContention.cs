using Microsoft.Data.Sqlite;

namespace Xuji.Core;

// Only for a known local read before taking ownership of work. A conflict
// never establishes whether a write succeeded and cannot authorize replay.
internal static class LocalReadContention {
    internal static bool IsTemporary(Exception error)=>error is SqliteException{SqliteErrorCode:5 or 6}||
        error is IOException{HResult:unchecked((int)0x80070020) or unchecked((int)0x80070021)};
}
