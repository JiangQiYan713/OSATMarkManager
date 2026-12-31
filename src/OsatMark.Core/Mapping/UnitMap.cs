using OsatMark.Core.Model;

namespace OsatMark.Core.Mapping;

public readonly record struct Cell(int Row, int Col);

/// <summary>
/// 标准编号与各视图坐标的唯一换算入口。标准编号按 Mark 视图编排；
/// 各工程视图只是对行、列做反向。
/// </summary>
public sealed class UnitMap
{
    private readonly Recipe _recipe;
    private readonly Cell[] _cells;      // 编号序 -> 内部坐标
    private readonly int[,] _units;      // 内部坐标 -> 标准编号
    private readonly Cell[] _laserCells; // laser 单元序 -> MARK 视图坐标

    public UnitMap(Recipe recipe)
    {
        _recipe = recipe;
        var mark = recipe.View(ProcessKeys.Mark).Orientation;
        _cells = Order(recipe.Numbering, Rows, Cols).Select(c => Flip(c, mark)).ToArray();
        _units = new int[Rows, Cols];
        for (var i = 0; i < _cells.Length; i++) _units[_cells[i].Row, _cells[i].Col] = i + recipe.Numbering.StartNo;
        _laserCells = Order(recipe.LaserOrder, Rows, Cols);
    }

    public int Rows => _recipe.Layout.Rows;
    public int Cols => _recipe.Layout.Cols;
    public int Count => _cells.Length;
    public bool Contains(int unit) => unit >= _recipe.Numbering.StartNo && unit < _recipe.Numbering.StartNo + Count;

    public Cell ToView(int unit, Orientation o)
    {
        if (!Contains(unit)) throw new UserFacingException($"单元编号 {unit} 超出配方范围");
        return Flip(_cells[unit - _recipe.Numbering.StartNo], o);
    }

    public int UnitAt(Cell viewCell, Orientation o)
    {
        var c = Flip(viewCell, o); // 反向操作的逆就是自身
        return _units[c.Row, c.Col];
    }

    /// <summary>按 laser 单元 No.1、2、3…… 的顺序返回标准编号。</summary>
    public IEnumerable<int> UnitsInLaserOrder()
    {
        var o = _recipe.View(ProcessKeys.Mark).Orientation;
        return _laserCells.Select(c => UnitAt(c, o));
    }

    /// <summary>某视图坐标在该工程坐标系下的 X（列）、Y（行），从 1 开始。</summary>
    public (int X, int Y) AxisLabel(Cell c, Corner origin) => (
        origin is Corner.TopLeft or Corner.BottomLeft ? c.Col + 1 : Cols - c.Col,
        origin is Corner.TopLeft or Corner.TopRight ? c.Row + 1 : Rows - c.Row);

    private Cell Flip(Cell c, Orientation o) => new(
        o.Porous == PorousSide.Bottom ? Rows - 1 - c.Row : c.Row,
        o.Notch == NotchSide.Right ? Cols - 1 - c.Col : c.Col);

    private static Cell[] Order(NumberingRule rule, int rows, int cols)
    {
        var bottom = rule.Start is Corner.BottomLeft or Corner.BottomRight;
        var right = rule.Start is Corner.TopRight or Corner.BottomRight;
        var (outer, inner) = rule.AlongRowFirst ? (rows, cols) : (cols, rows);
        var result = new Cell[rows * cols];
        var n = 0;
        for (var a = 0; a < outer; a++)
            for (var b = 0; b < inner; b++)
            {
                var k = rule.Serpentine && a % 2 == 1 ? inner - 1 - b : b;
                var (r, c) = rule.AlongRowFirst ? (a, k) : (k, a);
                result[n++] = new Cell(bottom ? rows - 1 - r : r, right ? cols - 1 - c : c);
            }
        return result;
    }
}
