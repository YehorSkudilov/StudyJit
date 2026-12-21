using StudyJit.ViewModels;

namespace StudyJit.Views;

public partial class ProPage : BasePage
{
    public ProPage(ProViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = viewModel;
    }
}
