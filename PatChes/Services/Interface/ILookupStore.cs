using System;
using System.Collections.Frozen;
using System.Threading.Tasks;
using PatChes.Models;
using DynamicData;

namespace PatChes.Services.Interface;

public enum LookupKind
{
    Comment,
    Method,
    CodeList,
    Dictionary,
    Dataset,
    Document
}

public interface ILookupStore
{
    IObservable<IChangeSet<Comment, int>> Comments { get; }
    IObservable<IChangeSet<Method, int>> Methods { get; }
    IObservable<IChangeSet<CodeList, int>> CodeLists { get; }
    IObservable<IChangeSet<Dictionary, int>> Dictionaries { get; }
    IObservable<IChangeSet<Dataset, int>> Datasets { get; }
    IObservable<IChangeSet<Document, int>> Documents { get; }

    FrozenDictionary<string, Comment> CommentsByUniqueId { get; }
    FrozenDictionary<string, Method> MethodsByUniqueId { get; }
    FrozenDictionary<string, CodeList> CodeListsByUniqueId { get; }
    FrozenDictionary<string, Dictionary> DictionariesByUniqueId { get; }
    FrozenDictionary<string, Document> DocumentsByUniqueId { get; }

    Task RefreshAsync(LookupKind kind);
    Task RefreshAllAsync();
    void EnsureLoadedForCurrentProject() { }
    void UpsertMethod(Method method);
    void RemoveMethod(int methodId);
}
