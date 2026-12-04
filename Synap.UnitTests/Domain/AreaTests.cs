using Synap.Domain;
using Synap.Shared.Domain.ValueObjects.Ids;

namespace Synap.UnitTests.Domain;

/// <summary>ambitos-y-tareas tarea 1.1: validación del dominio <see cref="Area"/> (specs/ambitos).</summary>
public class AreaTests
{
    private static UserId NewUserId() => UserId.Create(Guid.NewGuid()).Value;

    private static Area Root(string name = "Montrel", IEnumerable<string>? levels = null)
        => Area.CreateRoot(NewUserId(), name, levels, null, null, null).Value;

    [Fact]
    public void A_root_keeps_its_levels_in_order()
    {
        var area = Area.CreateRoot(NewUserId(), "Universidad", ["Año", "Cuatrimestre", "Asignatura"], null, "green", "graduation-cap").Value;

        Assert.True(area.IsRoot);
        Assert.Equal(["Año", "Cuatrimestre", "Asignatura"], area.LevelNames);
        Assert.Equal("green", area.Color);
        Assert.Equal("graduation-cap", area.Icon);
    }

    [Fact]
    public void A_root_without_levels_has_none()
        => Assert.Null(Root("Casa", []).LevelNames);

    [Fact]
    public void More_than_ten_levels_are_rejected()
    {
        var result = Area.CreateRoot(NewUserId(), "Montrel", Enumerable.Range(1, 11).Select(i => $"Nivel {i}"), null, null, null);

        Assert.True(result.IsFailure);
        Assert.Equal(Area.TooManyLevels, result.Error);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void A_blank_level_is_rejected(string level)
        => Assert.Equal(Area.EmptyLevel, Area.CreateRoot(NewUserId(), "Montrel", ["Cliente", level], null, null, null).Error);

    [Fact]
    public void A_level_longer_than_forty_characters_is_rejected()
        => Assert.Equal(Area.LevelTooLong, Area.CreateRoot(NewUserId(), "Montrel", [new string('x', 41)], null, null, null).Error);

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData(null)]
    public void A_blank_name_is_rejected(string? name)
        => Assert.Equal(Area.EmptyName, Area.CreateRoot(NewUserId(), name, null, null, null, null).Error);

    [Fact]
    public void A_name_longer_than_one_hundred_characters_is_rejected()
        => Assert.Equal(Area.NameTooLong, Area.CreateRoot(NewUserId(), new string('x', 101), null, null, null, null).Error);

    [Fact]
    public void A_kind_longer_than_forty_characters_is_rejected()
        => Assert.Equal(Area.KindTooLong, Area.CreateChild(NewUserId(), AreaId.Create(Guid.NewGuid()).Value, "ACME", new string('x', 41), null, null).Error);

    [Fact]
    public void Colors_and_icons_come_from_closed_sets()
    {
        var parent = AreaId.Create(Guid.NewGuid()).Value;

        Assert.Equal(Area.InvalidColor, Area.CreateChild(NewUserId(), parent, "ACME", null, "#ff0000", null).Error);
        Assert.Equal(Area.InvalidIcon, Area.CreateChild(NewUserId(), parent, "ACME", null, null, "rocket-ship").Error);
        Assert.True(Area.CreateChild(NewUserId(), parent, "ACME", "Cliente", "blue", "briefcase").IsSuccess);
    }

    [Fact]
    public void A_child_never_has_levels_and_keeps_its_own_kind()
    {
        var child = Area.CreateChild(NewUserId(), AreaId.Create(Guid.NewGuid()).Value, "  ACME  ", " Interno ", null, null).Value;

        Assert.False(child.IsRoot);
        Assert.Equal("ACME", child.Name);
        Assert.Equal("Interno", child.Kind);
        Assert.Null(child.LevelNames);
    }

    [Theory]
    [InlineData("ACME", "acme")]
    [InlineData("Cálculo", "calculo")]
    [InlineData("  Ñandú  ", "nandu")]
    public void The_name_key_ignores_case_and_accents(string name, string key)
        => Assert.Equal(key, AreaNames.Key(name));

    [Fact]
    public void Editing_renames_and_changes_levels_only_on_a_root()
    {
        var root = Root("Montrel", ["Cliente"]);

        Assert.True(root.Edit("Montrel SL", null, "teal", null, ["Cuenta", "Proyecto"]).IsSuccess);
        Assert.Equal("Montrel SL", root.Name);
        Assert.Equal("montrel sl", root.NameKey);
        Assert.Equal(["Cuenta", "Proyecto"], root.LevelNames);

        var child = Area.CreateChild(NewUserId(), root.Id, "ACME", "Cliente", null, null).Value;
        Assert.True(child.Edit("ACME", "Cliente", null, null, ["ignorado"]).IsSuccess);
        Assert.Null(child.LevelNames);
    }

    [Fact]
    public void Editing_validates_like_creation()
    {
        var root = Root();

        Assert.Equal(Area.EmptyName, root.Edit("", null, null, null, null).Error);
        Assert.Equal("Montrel", root.Name);
    }

    [Fact]
    public void A_root_moved_under_another_element_loses_its_levels()
    {
        var root = Root("Montrel", ["Cliente"]);

        Assert.True(root.MoveTo(AreaId.Create(Guid.NewGuid()).Value).IsSuccess);
        Assert.False(root.IsRoot);
        Assert.Null(root.LevelNames);

        Assert.True(root.MoveTo(null).IsSuccess);
        Assert.True(root.IsRoot);
    }

    [Fact]
    public void An_element_cannot_be_moved_under_itself()
    {
        var root = Root();

        Assert.Equal(Area.CyclicMove, root.MoveTo(root.Id).Error);
        Assert.True(root.IsRoot);
    }

    [Fact]
    public void Archiving_keeps_the_first_moment_and_restoring_clears_it()
    {
        var area = Root();
        var first = new DateTime(2026, 12, 1, 9, 0, 0, DateTimeKind.Utc);

        area.Archive(first);
        area.Archive(first.AddDays(1));
        Assert.Equal(first, area.ArchivedAt);

        area.Restore();
        Assert.Null(area.ArchivedAt);
    }

    // ---- Orden manual (tarea 1.14) ----

    private static List<Area> Children(params string[] names)
    {
        var parent = Root();
        var children = names.Select(n => Area.CreateChild(parent.UserId, parent.Id, n, null, null, null).Value).ToList();
        for (var i = 0; i < children.Count; i++)
        {
            children[i].PlaceAt(i);
        }

        return children;
    }

    [Fact]
    public void Reordering_writes_positions_in_the_given_order()
    {
        var children = Children("Cuarto", "Primero", "Segundo", "Tercero");
        var byName = children.ToDictionary(c => c.Name);

        var result = Area.Reorder(children, new[] { "Primero", "Segundo", "Tercero", "Cuarto" }.Select(n => byName[n].Id.Value).ToList());

        Assert.True(result.IsSuccess);
        Assert.Equal(["Primero", "Segundo", "Tercero", "Cuarto"], children.OrderBy(c => c.Position).Select(c => c.Name));
    }

    [Fact]
    public void An_incomplete_duplicated_or_foreign_order_is_rejected_and_nothing_changes()
    {
        var children = Children("A", "B", "C");
        var ids = children.Select(c => c.Id.Value).ToList();

        foreach (var order in new List<Guid>[] { [ids[2], ids[0]], [ids[2], ids[0], ids[0]], [ids[2], ids[1], Guid.NewGuid()] })
        {
            var result = Area.Reorder(children, order);
            Assert.Equal(Area.InvalidOrder, result.Error);
        }

        Assert.Equal([0, 1, 2], children.Select(c => c.Position));
    }

    [Fact]
    public void Archived_siblings_are_left_out_of_the_order_and_keep_their_place_behind()
    {
        var children = Children("A", "B", "C");
        children[1].Archive(DateTime.UtcNow);

        var result = Area.Reorder(children, [children[2].Id.Value, children[0].Id.Value]);

        Assert.True(result.IsSuccess);
        Assert.Equal(["C", "A", "B"], children.OrderBy(c => c.Position).Select(c => c.Name));
    }
}
