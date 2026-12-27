# Fonts for PDF documents

DejaVu Sans 2.37 (see `LICENSE`), reduced to Latin, Greek and Cyrillic letters and common signs with fontTools, so that a
one-page invoice stays near 100 KB:

    python3 -m fontTools.subset DejaVuSans.ttf --no-hinting --layout-features='' --name-IDs='*' --notdef-outline \
      --unicodes="U+0020-024F,U+0300-036F,U+0370-03FF,U+0400-045F,U+1E00-1EFF,U+2010-2027,U+2030-203A,U+20A0-20BF,U+2116,U+2122,U+2150-215F,U+2212,U+FFFD"

Do the same for `DejaVuSans-Bold.ttf`.
