//***************************************************************************************
// Writer: Esper
// Contact: https://www.espergames.com/contact
//***************************************************************************************

using System.Threading;
using UnityEngine;
using UnityEngine.Events;

namespace Esper.ESave.Threading
{
    public class SaveFileOperation
    {
        /// <summary>
        /// The current state of the operation.
        /// </summary>
        private volatile OperationState currentState;
        public OperationState state => currentState;

        private volatile bool cancellationRequested;
        private System.Action action;

        private bool inBackground;

        /// <summary>
        /// This is invoked when the operation has completed, canceled, or failed. Events are cleared
        /// after they are invoked.
        /// </summary>
        public UnityEvent onOperationEnded { get; private set; } = new();

        private static SynchronizationContext mainThreadContext;

        /// <summary>
        /// Constructor.
        /// </summary>
        /// <param name="action">The action to execute.</param>
        /// <param name="inBackground">If this operation should be executed in the background..</param>
        public SaveFileOperation(System.Action action, bool inBackground)
        {
            this.action = action;
            this.inBackground = inBackground;
        }

        /// <summary>
        /// Starts the operation.
        /// </summary>
        public void Start()
        {
            if (currentState != OperationState.None)
            {
                return;
            }

            currentState = OperationState.Ongoing;
            System.Action operation = () =>
            {
                if (cancellationRequested)
                {
                    currentState = OperationState.Canceled;
                    return;
                }

                try
                {
                    action();
                    currentState = cancellationRequested ? OperationState.Canceled : OperationState.Completed;
                }
                catch (System.Exception ex)
                {
                    Debug.LogWarning($"Save File Operation: Failed. Error: {ex}");
                    currentState = OperationState.Failed;
                }
            };

            if (!inBackground)
            {
                operation();
                OnOperationEnded();
            }
            else
            {
                if (mainThreadContext == null)
                {
                    mainThreadContext = SynchronizationContext.Current;
                }

                Thread thread = new(() =>
                {
                    operation();
                    mainThreadContext.Post(_ => OnOperationEnded(), null);
                });

                thread.IsBackground = true;
                thread.Start();
            }
        }

        /// <summary>
        /// Cancels the operation.
        /// </summary>
        public void Cancel()
        {
            cancellationRequested = true;
        }

        /// <summary>
        /// Executes operation ended events.
        /// </summary>
        private void OnOperationEnded()
        {
            onOperationEnded.Invoke();
            onOperationEnded.RemoveAllListeners();
        }

        /// <summary>
        /// Operation state.
        /// </summary>
        public enum OperationState
        {
            None,
            Ongoing,
            Completed,
            Canceled,
            Failed
        }
    }
}