param(
    [string]$OutputDirectory = (Join-Path $PSScriptRoot '..\test-data\smart-analysis')
)

Add-Type -AssemblyName System.Drawing

New-Item -ItemType Directory -Force -Path $OutputDirectory | Out-Null
$font = New-Object System.Drawing.Font('Consolas', 24)
$brush = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::Black)
$paper = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::White)

function New-TestDocument([string]$Name, [string[]]$Lines) {
    $width = 1200
    $height = [Math]::Max(900, 180 + ($Lines.Count * 42))
    $bitmap = New-Object System.Drawing.Bitmap($width, $height)
    $graphics = [System.Drawing.Graphics]::FromImage($bitmap)
    $graphics.Clear([System.Drawing.Color]::White)
    $y = 70
    foreach ($line in $Lines) {
        $graphics.DrawString($line, $font, $brush, 70, $y)
        $y += 42
    }
    $path = Join-Path $OutputDirectory $Name
    $bitmap.Save($path, [System.Drawing.Imaging.ImageFormat]::Png)
    $graphics.Dispose()
    $bitmap.Dispose()
}

New-TestDocument '01-fictional-grocery-receipt.png' @(
    'SUNNY MOCK MARKET',
    'FICTIONAL TEST RECEIPT',
    'Date: 2026-12-20',
    '8 Tomatoes 1.25 10.00',
    '2 Milk 3.49 6.98',
    '1 Whole Wheat Bread 4.50 4.50',
    '3 Apples 0.80 2.40',
    'Subtotal 23.88',
    'Sales Tax 1.91',
    'Total 25.79',
    'Payment Method: Debit',
    'Thank you for shopping'
)

New-TestDocument '02-fictional-dining-receipt.png' @(
    'MOONLIGHT CAFE',
    'FICTIONAL TEST RECEIPT',
    'Date: 2026-12-21',
    '2 Coffee 4.25 8.50',
    '1 Veggie Pizza 16.00',
    '2 Dessert 5.50 11.00',
    'Subtotal 35.50',
    'Sales Tax 2.84',
    'Total 38.34',
    'Payment Method: Credit',
    'Thank you for dining'
)

New-TestDocument '03-fictional-giving-receipt.png' @(
    'COMMUNITY LIGHT CENTER',
    'FICTIONAL GIVING RECEIPT',
    'Date: 2026-12-22',
    'Tithing Offering 125.00',
    'Donation 25.00',
    'Total 150.00',
    'Payment Method: Debit',
    'Thank you for your giving'
)

New-TestDocument '04-fictional-utility-invoice.png' @(
    'BRIGHT CITY ELECTRIC',
    'FICTIONAL UTILITY INVOICE',
    'Invoice Number: TEST-1042',
    'Date: 2026-12-23',
    'Electric Service 86.40',
    'Usage Charge 42.15',
    'Total Due 128.55',
    'Account: FICTIONAL-0001'
)

New-TestDocument '05-fictional-refund-credit.png' @(
    'MOCK HOME GOODS',
    'FICTIONAL REFUND RECEIPT',
    'Date: 2026-12-24',
    'Return Lamp 32.00',
    'Refund Credit 32.00',
    'Total 32.00',
    'Payment Method: Credit',
    'Refund approved'
)

New-TestDocument '06-fictional-ambiguous-review.png' @(
    'FICTIONAL DOCUMENT',
    'Date unavailable',
    'Sender not listed',
    'Handwritten note for review',
    'Please verify this document manually'
)

Write-Host "Created fictional smart-analysis documents in $OutputDirectory"
