using Microsoft.Xna.Framework;

namespace WC2.ScenarioEditor;

/// <summary>
/// 一次笔画的连续采样、地块去重和撤销分组。不决定地块命中方式或布置效果，
/// 调用方提供屏幕遮挡、圆形命中和批量执行回调；所有坐标和半径均为逻辑屏幕单位。
/// </summary>
public sealed class ScenarioBrushStroke
{
    private readonly HashSet<int> visited = [];
    private ScenarioDocument document;
    public bool Active => document != null;
    public Vector2 Position
    {
        get; private set;
    }
    public bool FeedbackPlayed
    {
        get; set;
    }

    /// <summary>开始一笔；必须先结束上一笔。命中起点由调用方随后调用 Move 完成。</summary>
    public void Begin(ScenarioDocument target, Vector2 position)
    {
        if (Active)
            throw new InvalidOperationException("请先结束当前笔画");
        ArgumentNullException.ThrowIfNull(target);
        target.BeginEditGroup();
        document = target;
        Position = position;
        FeedbackPlayed = false;
        visited.Clear();
    }

    /// <summary>
    /// 从上一位置扫到终点；采样步长不超过 max(3, radius/2)。屏蔽 UI 内采样点，
    /// 每笔每个地块最多执行一次；按 ID 排序后一次回调，保持命令执行顺序稳定。
    /// 终点落入 UI 时不执行这一段，但更新位置，保持原来的越过 UI 行为。
    /// </summary>
    public void Move(Vector2 to, float radius, Func<Vector2, bool> blocked, Func<Vector2, float, IEnumerable<int>> hit, Action<int[]> apply)
    {
        if (!Active)
            return;
        if (!float.IsFinite(radius) || radius <= 0)
            throw new ArgumentOutOfRangeException(nameof(radius));
        var from = Position;
        Position = to;
        if (blocked(to))
            return;
        var hits = new HashSet<int>();
        int steps = Math.Max(1, (int)MathF.Ceiling(Vector2.Distance(from, to) / Math.Max(3, radius * .5f)));
        for (int i = 0; i <= steps; i++)
        {
            var point = Vector2.Lerp(from, to, i / (float)steps);
            if (!blocked(point))
                foreach (int id in hit(point, radius))
                    hits.Add(id);
        }

        var fresh = hits.Where(id => visited.Add(id)).Order().ToArray();
        if (fresh.Length > 0)
            apply(fresh);
    }

    /// <summary>整笔提交为一次撤销记录；cancel=true 恢复笔画开始前的数据。返回是否结束了有效笔画。</summary>
    public bool End(bool cancel = false)
    {
        if (document == null)
            return false;
        var target = document;
        document = null;
        visited.Clear();
        target.EndEditGroup(cancel);
        return true;
    }
}
