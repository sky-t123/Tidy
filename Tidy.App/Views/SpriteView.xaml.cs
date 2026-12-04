using System.Windows.Controls;

namespace Tidy.App.Views;

/// <summary>
/// The pet. The rest of the app only talks to <see cref="State"/> and <see cref="FacingRight"/>;
/// how it looks lives entirely in <see cref="PetCanvas"/>, so new art can replace it without touching anything else.
/// </summary>
public partial class SpriteView : UserControl
{
    public SpriteView() => InitializeComponent();

    public SpriteState State
    {
        get => Pet.State;
        set => Pet.State = value;
    }

    public bool FacingRight
    {
        get => Pet.FacingRight;
        set => Pet.FacingRight = value;
    }
}
