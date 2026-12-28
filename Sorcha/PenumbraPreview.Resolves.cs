using Dalamud.Game.ClientState.Objects.Types;
using Penumbra.Api.IpcSubscribers;

namespace Sorcha;

// Which file Penumbra serves an actor for a game path.
internal sealed partial class PenumbraPreview
{
    private readonly ResolveGameObjectPath resolveGameObjectPath;

    // A mod file's full path, another game path for a swap, or the path itself when nothing changes it; null without a
    // preview actor or an answer. Penumbra answers from the actor's collection with the studio's temporary settings.
    public string? ServedToPreviewActor(string gamePath) => activeObjectIndex is { } index ? ServedTo(index, gamePath) : null;

    // The same for any actor, also before anything is previewed on it.
    public string? ServedTo(IGameObject? actor, string gamePath) => actor is null ? null : ServedTo(actor.ObjectIndex, gamePath);

    private string? ServedTo(int index, string gamePath)
    {
        try
        {
            return resolveGameObjectPath.Invoke(gamePath, index);
        }
        catch (Exception exception)
        {
            log.Warning("Sorcha could not ask Penumbra which file the actor loads ({ErrorType}).", exception.GetType().Name);
            return null;
        }
    }

    // Animation-test support (SorchaWindow.AnimationTest.cs): every file the game asks Penumbra for on behalf of an actor,
    // as (actor address, game path, path Penumbra resolved it to), until the returned subscription is disposed. Penumbra
    // raises it for each load, from whichever thread loads the file, so only a test subscribes, and only while it runs.
    public IDisposable WatchResolves(Action<nint, string, string> resolved)
        => GameObjectResourcePathResolved.Subscriber(pluginInterface, resolved);
}
