using System.ComponentModel.Composition;
using System.Windows;

namespace NINA.Plugin.ClearOMeter {

    [Export(typeof(ResourceDictionary))]
    public partial class Icons : ResourceDictionary {

        public Icons() {
            InitializeComponent();
        }
    }
}
