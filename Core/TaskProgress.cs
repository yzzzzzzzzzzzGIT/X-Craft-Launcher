using System;

namespace XCraft.Core
{
    /// <summary>底部进度条的显示状态快照。</summary>
    public sealed class TaskProgressSnapshot
    {
        public bool Visible { get; set; }
        public double Percent { get; set; }
        public bool Indeterminate { get; set; }
        public string Text { get; set; }
        public string Kind { get; set; }

        public static readonly TaskProgressSnapshot Hidden = new TaskProgressSnapshot
        {
            Visible = false, Percent = 0, Text = "", Kind = null
        };
    }

    /// <summary>耗时操作的种类，只用于日志与文案。</summary>
    public static class TaskKind
    {
        public const string Download = "下载";
        public const string Install = "安装";
        public const string Launch = "启动游戏";
        public const string Verify = "校验文件";
    }

    /// <summary>
    /// 底部进度条的唯一状态源。空闲（没在跑任务）时整条隐藏、不占位置；
    /// Begin/Update 才让它出现。无 UI 依赖，自检可以直接验「空闲隐藏」。
    /// </summary>
    public sealed class TaskProgressModel
    {
        private readonly object _gate = new object();

        public event Action<TaskProgressSnapshot> Changed;

        public TaskProgressSnapshot Current { get; private set; }

        public TaskProgressModel()
        {
            Current = TaskProgressSnapshot.Hidden;
        }

        public bool Visible { get { return Current.Visible; } }

        public void Begin(string kind, string text)
        {
            Set(new TaskProgressSnapshot
            {
                Visible = true,
                Percent = 0,
                Indeterminate = true,
                Text = text ?? "",
                Kind = kind
            });
        }

        public void Update(double percent, string text)
        {
            TaskProgressSnapshot cur = Current;
            bool finite = !double.IsNaN(percent) && !double.IsInfinity(percent);
            double value = finite ? Math.Max(0, Math.Min(100, percent)) : 0;
            Set(new TaskProgressSnapshot
            {
                // 有进度回调就一定在跑任务：没 Begin 过也要出现，避免进度条停在隐藏态
                Visible = true,
                Percent = value,
                Indeterminate = !finite,
                Text = string.IsNullOrEmpty(text) ? cur.Text : text,
                Kind = cur.Kind
            });
        }

        public void End()
        {
            Set(TaskProgressSnapshot.Hidden);
        }

        public TaskProgressSnapshot Snapshot()
        {
            TaskProgressSnapshot cur = Current;
            return new TaskProgressSnapshot
            {
                Visible = cur.Visible,
                Percent = cur.Percent,
                Indeterminate = cur.Indeterminate,
                Text = cur.Text,
                Kind = cur.Kind
            };
        }

        private void Set(TaskProgressSnapshot next)
        {
            lock (_gate) Current = next;
            Action<TaskProgressSnapshot> handler = Changed;
            if (handler != null)
            {
                try
                {
                    handler(next);
                }
                catch
                {
                }
            }
        }
    }

    /// <summary>全局那一份，界面和下载页共用。</summary>
    public static class TaskProgress
    {
        public static readonly TaskProgressModel Shared = new TaskProgressModel();
    }
}
