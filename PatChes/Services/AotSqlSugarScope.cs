using System;
using System.Collections.Generic;
using System.Linq;
using SqlSugar;

namespace PatChes.Services;

/// <summary>
/// A NativeAOT-safe <see cref="SqlSugarScope"/> subclass.
/// SqlSugar's default <see cref="SqlSugarScope.GetContext"/> inspects <see cref="System.Diagnostics.StackTrace"/>
/// to detect <c>IAsyncStateMachine</c> frames and falls back to <c>ThreadLocal</c> when none are found.
/// Under NativeAOT, <c>StackFrame.GetMethod()</c> returns <c>null</c> for compiled async state machines,
/// causing <see cref="SqlSugarScope"/> to silently fall back to <c>ThreadLocal</c> and split open SQLite
/// transactions across thread-pool threads (self-deadlocking with SQLITE_BUSY for <c>CommandTimeOut = 300s</c>).
/// Always storing the scoped client in <see cref="CallContextAsync{T}"/> (<c>AsyncLocal</c>) works
/// identically for both synchronous and asynchronous execution without stack walking.
/// </summary>
public sealed class AotSqlSugarScope : SqlSugarScope
{
    private readonly List<ConnectionConfig> _configs;
    private readonly Action<SqlSugarClient>? _configAction;
    private readonly string _scopeKey;

    public AotSqlSugarScope(List<ConnectionConfig> configs, Action<SqlSugarClient>? configAction = null)
        : base(configs, configAction)
    {
        _configs = configs;
        _configAction = configAction;
        _scopeKey = $"AotSqlSugarScope_{Guid.NewGuid():N}";
    }

    protected override SqlSugarClient GetContext()
    {
        var data = CallContextAsync<SqlSugarClient>.GetData(_scopeKey);
        if (data == null)
        {
            var copyConfigs = _configs.Select(UtilMethods.CopyConfig).ToList();
            data = new SqlSugarClient(copyConfigs);
            _configAction?.Invoke(data);
            CallContextAsync<SqlSugarClient>.SetData(_scopeKey, data);
        }

        return data;
    }

    public SqlSugarClient CreateIsolatedClient()
    {
        var copyConfigs = _configs.Select(UtilMethods.CopyConfig).ToList();
        var client = new SqlSugarClient(copyConfigs);
        _configAction?.Invoke(client);
        return client;
    }
}

public static class SqlSugarClientExtensions
{
    public static SqlSugarClient CreateIsolatedClient(this ISqlSugarClient sqlSugar)
    {
        if (sqlSugar is AotSqlSugarScope aotScope)
            return aotScope.CreateIsolatedClient();

        sqlSugar.AsTenant().IsAnyConnection("setting");
        return sqlSugar.CopyNew();
    }
}
