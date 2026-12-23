using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using VitraPdf.Core;

namespace VitraPdf.App.Reader;

public sealed partial class ReaderView
{
    /// <summary>Whether a document is shown, so that the guide can try something on it.</summary>
    internal bool IsReady => _layout is not null;

    /// <summary>The control a step of the tour points at.</summary>
    internal FrameworkElement? TourTarget(string id)
    {
        switch (id)
        {
            case "page": return Scroller;
            case "panel": return PanelButton;
            case "tools":
                ShowAnnotate(true);
                return ToolButtons;
            case "note":
                ShowAnnotate(true);
                return ToolButtons.Children.OfType<Microsoft.UI.Xaml.Controls.Primitives.ToggleButton>().FirstOrDefault(b => (string)b.Tag == "Note");
            case "info": return InspectorButton;
            case "sign": return SignButton;
            default: return null;
        }
    }

    /// <summary>Does what a "Try it" button in the guide describes, on this document.</summary>
    internal void Guide(GuideAction action)
    {
        void Open(DropDownButton button) => button.Flyout?.ShowAt(button);
        void Annotate(Action use)
        {
            ShowAnnotate(true);
            use();
        }
        void Panel(SelectorBarItem tab)
        {
            PanelTabs.SelectedItem = tab;
            ShowPanel(true);
        }

        switch (action)
        {
            case GuideAction.None:
            case GuideAction.OpenFile:
            case GuideAction.Desk:
            case GuideAction.Library:
            case GuideAction.Palette:
                break; // the window does these
            case GuideAction.Find: OpenSearch(); break;
            case GuideAction.GoToPage:
                PageBox.Focus(FocusState.Keyboard);
                PageBox.SelectAll();
                break;
            case GuideAction.Layout: Open(ViewButton); break;
            case GuideAction.Panel: Panel(MarksTab); break;
            case GuideAction.Bookmark: AddBookmark(); break;
            case GuideAction.ListNotes: Panel(NotesTab); break;
            case GuideAction.Highlight: Annotate(() => UseTool(Tool.Highlight)); break;
            case GuideAction.Pen: Annotate(() => UseTool(Tool.Pen)); break;
            case GuideAction.TextBox: Annotate(() => UseTool(Tool.Text)); break;
            case GuideAction.Note: Annotate(() => UseTool(Tool.Note)); break;
            case GuideAction.PageMenu: Open(PageMenuButton); break;
            case GuideAction.Inspector: ShowInspector(true); break;
            case GuideAction.Sign: Open(SignButton); break;
            case GuideAction.Print: Print(); break;
        }
    }
}
