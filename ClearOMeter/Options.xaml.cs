using System.ComponentModel.Composition;
using System.Windows;

namespace NINA.Plugin.ClearOMeter {

    [Export(typeof(ResourceDictionary))]
    partial class Options : ResourceDictionary {

        public Options() {
            InitializeComponent();
        }
    }
}
