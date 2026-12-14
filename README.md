# ExamCreator-Eto.Forms

The question editor and print preview use Microsoft Edge WebView2 Runtime on Windows and WebKitGTK on Linux.

Edit the question and explanation directly in the Question and Answer tab. Copy a table from Word or another HTML-aware application and paste it into either editor.

Use **File → Save** or **Save As** to set the active `.cesx` file. **File → Auto Save → Enabled** updates that file at the interval chosen with the slider and keeps the previous version alongside it as `.autosave.bak`.

Use **File → Print / Export PDF** to choose exam content and open the print preview. Choose your printer or a PDF destination in the system print dialog.

Use **File → Import PDF Questions…** with an exam open. Choose a page range, optionally group by PDF headings, and review the questions before importing. PDF import requires Python 3 and PyMuPDF. On Windows, install PyMuPDF into the environment used by `python`. On Linux, install it into the environment used by `python3`. Set `CERTEXAM_PDF_PYTHON` to a virtual environment's Python executable if needed.
