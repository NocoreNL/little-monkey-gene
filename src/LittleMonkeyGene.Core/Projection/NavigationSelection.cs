namespace LittleMonkeyGene;

/// <summary>
/// A navigation in a selection, with what was selected of the related entity.
/// </summary>
/// <param name="Name">The navigation's name as registered in the API model.</param>
/// <param name="Child">The selection of the related entity.</param>
internal sealed record NavigationSelection(string Name, EntitySelection Child);
