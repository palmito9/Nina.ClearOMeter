using System;
using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace NINA.Plugin.ClearOMeter.Sequencer {

    // Visible while the bound width is at least the converter parameter, collapsed below it. Used to drop the words
    // next to the collapsed graphs when the sequencer column gets narrow, so the graphs keep the room instead.
    //
    // Bind this to the width of the container, never to the width of a sibling the hidden element competes with:
    // hiding a label would then widen that sibling, which would show the label again, and the layout would oscillate.
    public class WideEnoughConverter : IValueConverter {

        public object Convert(object value, Type targetType, object parameter, CultureInfo culture) {
            if (!(value is double width) || double.IsNaN(width)) {
                return Visibility.Visible;
            }
            var minimum = parameter == null ? 0d : System.Convert.ToDouble(parameter, CultureInfo.InvariantCulture);
            return width >= minimum ? Visibility.Visible : Visibility.Collapsed;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) {
            throw new NotSupportedException();
        }
    }
}
