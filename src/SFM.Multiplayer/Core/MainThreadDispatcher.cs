using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using UnityEngine;

namespace SFM.Multiplayer.Core;

public static class MainThreadDispatcher
{
    private static readonly ConcurrentQueue<Action> ExecutionQueue = new();
    private static readonly List<(float executeTime, Action action)> DelayedActions = new();

    public static void Enqueue(Action action)
    {
        if (action == null)
            return;

        ExecutionQueue.Enqueue(action);
    }

    public static void EnqueueDelayed(Action action, float delaySeconds)
    {
        if (action == null)
            return;

        lock (DelayedActions)
        {
            DelayedActions.Add((Time.unscaledTime + delaySeconds, action));
        }
    }

    public static void Update()
    {
        while (ExecutionQueue.TryDequeue(out var action))
        {
            try
            {
                action.Invoke();
            }
            catch (Exception ex)
            {
                Plugin.Log.LogError($"[MainThreadDispatcher] Error executing action: {ex}");
            }
        }

        lock (DelayedActions)
        {
            for (int i = DelayedActions.Count - 1; i >= 0; i--)
            {
                if (Time.unscaledTime >= DelayedActions[i].executeTime)
                {
                    var act = DelayedActions[i].action;
                    DelayedActions.RemoveAt(i);
                    try
                    {
                        act.Invoke();
                    }
                    catch (Exception ex)
                    {
                        Plugin.Log.LogError($"[MainThreadDispatcher] Error executing delayed action: {ex}");
                    }
                }
            }
        }
    }
}
