using Avalonia.Headless.XUnit;

namespace Coder.App.Tests;

public sealed partial class WorkbenchUiTests
{
    /// <summary>An Angular template in the editor: bindings, interpolation, pipes and control flow are colored.</summary>
    [AvaloniaFact]
    public async Task Angular_templates_are_colored()
    {
        var folder = Directory.CreateTempSubdirectory("coder-angular-colors-").FullName;
        var (window, workbench) = CreateWindow();
        try
        {
            var file = Path.Combine(folder, "booking.component.html");
            await File.WriteAllTextAsync(file, """
                <!-- The booking's times -->
                @if (bookingForm.get('endTime'); as endTime) {
                  <div class="flex flex-col gap-2" [class.invalid]="endTime.invalid">
                    <label for="end">Ends at {{ booking.end | date: 'HH:mm' }}</label>
                    <p-datepicker
                      inputId="end"
                      formControlName="endTime"
                      [showTime]="true"
                      (onSelect)="refreshPrice($event)"
                    ></p-datepicker>
                    <lib-form-control-error
                      class="whitespace-nowrap"
                      [control]="spaceForm.get('endTime')"
                    ></lib-form-control-error>
                  </div>
                } @else {
                  @for (slot of slots; track slot.id) {
                    <button #slotButton *ngIf="!slot.taken" (click)="pick(slot)">{{ slot.label }}</button>
                  } @empty {
                    <span>No free slots &mdash; try another day.</span>
                  }
                }

                """, TestContext.Current.CancellationToken);
            window.Show();
            await workbench.OpenFileAsync(file);
            Render(window);
            Save(window, "angular-template-colors");
            Assert.Equal("html", workbench.Editors.ActiveEditor!.Language.Id);
        }
        finally
        {
            window.Close();
            DeleteFolder(folder);
        }
    }
}
