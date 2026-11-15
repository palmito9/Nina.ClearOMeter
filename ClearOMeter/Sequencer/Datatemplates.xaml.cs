using System.ComponentModel.Composition;
using System.Windows;

namespace NINA.Plugin.ClearOMeter.Sequencer {

    [Export(typeof(ResourceDictionary))]
    public partial class Datatemplates : ResourceDictionary {

        public Datatemplates() {
            InitializeComponent();
        }
    }
}
