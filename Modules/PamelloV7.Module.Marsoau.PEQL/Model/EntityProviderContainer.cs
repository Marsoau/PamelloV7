using System.ComponentModel;
using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using PamelloV7.Framework.Attributes;
using PamelloV7.Framework.Entities;
using PamelloV7.Framework.Entities.Base;
using PamelloV7.Framework.Extensions;
using PamelloV7.Framework.Logging;
using PamelloV7.Framework.Platforms;
using PamelloV7.Framework.Repositories;
using PamelloV7.Framework.Services;
using PamelloV7.Framework.Services.PEQL;

namespace PamelloV7.Module.Marsoau.PEQL.Model;

public class EntityProviderContainer
{
    private readonly IServiceProvider _services;
    
    private readonly IEntityQueryService _peql;
    
    private readonly IPlatformService _platforms;
    
    public string Name { get; }
    public Type Type { get; }
    public readonly object Provider;
    
    public readonly MethodInfo[] Methods;
    
    public EntityProviderContainer(string name, Type type, object provider, IServiceProvider services)
    {
        _services = services;
        
        _peql = services.GetRequiredService<IEntityQueryService>();
        
        _platforms = services.GetRequiredService<IPlatformService>();
        
        Name = name;
        Type = type;
        Provider = provider;
        
        Methods = Type.GetMethods();
    }

    public IPamelloEntity GetById(int id, IPamelloUser scopeUser) {
        var method = Methods.FirstOrDefault(method => method.GetCustomAttribute<IdPointAttribute>() is not null);
        if (method is null) throw new Exception($"Provider {Name} does not support id point");
        
        return (IPamelloEntity)method.Invoke(Provider, [scopeUser, id])!;
    }
    
    public async Task<IPamelloEntity?> GetByNameAsync(string name, IPamelloUser scopeUser) {
        var method = Methods.FirstOrDefault(method => method.GetCustomAttribute<NamePointAttribute>() is not null);
        if (method is null) throw new Exception($"Provider {Name} does not have a name point");
        
        var result = method.Invoke(Provider, [scopeUser, name]);
        return result switch {
            null => null,
            Task task => await (dynamic)task as IPamelloEntity,
            _ => result as IPamelloEntity
        };
    }

    public async Task<IEnumerable<IPamelloEntity>> GetFromPointAsync(string pointName, string stringArgs, IPamelloUser scopeUser) {
        var method = Methods.FirstOrDefault(method => method.GetCustomAttribute<ValuePointAttribute>()?.Is(pointName) ?? false);
        if (method is null) {
            var query = stringArgs.Length == 0 ? pointName : $"{pointName}({stringArgs})";
            
            var nameResult = await GetByNameAsync(query, scopeUser);
            if (nameResult is not null) return [nameResult];
            
            if (Provider is not IPamelloSongRepository songs) return [];

            var vtkTimeStart = DateTime.Now;
            var singleSongKey = _platforms.GetSongPlatformKey(query);
            var manySongsKeys = await _platforms.GetSongPlatformManyKeys(query).ToListAsync();
            
            Output.Write($"s: {singleSongKey}, p: {manySongsKeys.Count} [{DateTime.Now - vtkTimeStart}]");

            if (manySongsKeys.Count == 0) {
                if (singleSongKey is null) return [];
                
                if (await songs.GetByPlatformKeyAsync(scopeUser, singleSongKey, true) is { } song)
                    return [song];
                
                Output.Write($"Failed to one of many songs: {singleSongKey}");

                return [];
            }
            
            var psiTimeStart = DateTime.Now;
            
            Console.WriteLine($"before tasks: {DateTime.Now - psiTimeStart}");
            var songsTasks = manySongsKeys.Select(key => songs.GetByPlatformKeyAsync(scopeUser, key, true)).ToList();
            Console.WriteLine($"after tasks: {DateTime.Now - psiTimeStart}");
            
            var newSongs = (await Task.WhenAll(songsTasks)).OfType<IPamelloSong>();
            
            Console.WriteLine($"after await: {DateTime.Now - psiTimeStart}");
            
            return newSongs;
        }

        var argumentsInfos = method.GetParameters();
        var stringArgsValues = stringArgs.Length > 0 ? stringArgs.SplitArgs(',') : [];
        var arguments = new object?[argumentsInfos.Length - 1];

        for (var i = 0; i < argumentsInfos.Length - 1; i++) {
            var strArg = stringArgsValues.ElementAtOrDefault(i);
            var type = argumentsInfos[i + 1].ParameterType;

            Output.Write($"looking at {argumentsInfos[i + 1].Name} of type {type}");

            if (strArg is null) {
                Output.Write($"strArg {strArg} is null");
                if (argumentsInfos[i + 1].HasDefaultValue) {
                    Output.Write($"Default value: {argumentsInfos[i + 1].DefaultValue}");
                    arguments[i] = argumentsInfos[i + 1].DefaultValue;
                }
                else {
                    Output.Write("Setting null");
                    arguments[i] = null;
                }
                
                continue;
            }

            if (type.IsAssignableTo(typeof(IPamelloEntity))) {
                arguments[i] = await _peql.ReflectiveGetSingleAsync(type, strArg, scopeUser);
            }
            else if (
                type.IsGenericType
                && type.GetGenericTypeDefinition() == typeof(IEnumerable<>)
                && type.GenericTypeArguments.First() is { } entityType
                && entityType.IsAssignableTo(typeof(IPamelloEntity))
            ) {
                arguments[i] = await _peql.ReflectiveGetAsync(entityType, strArg, scopeUser);
            }
            else {
                arguments[i] = TypeDescriptor.GetConverter(argumentsInfos[i + 1].ParameterType).ConvertFromString(strArg);
            }
        }
        
        var result = method.Invoke(Provider, new object[] {scopeUser}.Concat(arguments).ToArray());
        return result switch {
            null => [],
            Task task => (IEnumerable<IPamelloEntity>) await (dynamic)task,
            _ => (IEnumerable<IPamelloEntity>)result 
        };
    }
}
