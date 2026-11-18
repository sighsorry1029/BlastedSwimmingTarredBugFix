param(
    [Parameter(Mandatory = $true)][string]$GameAssembly,
    [string]$CecilAssembly = 'C:\Program Files (x86)\Steam\steamapps\common\Valheim\BepInEx\core\Mono.Cecil.dll'
)

$ErrorActionPreference = 'Stop'
Add-Type -LiteralPath $CecilAssembly
$moduleAssembly = [Mono.Cecil.AssemblyDefinition]::ReadAssembly((Resolve-Path -LiteralPath $GameAssembly).Path)
$script:assertions = 0
function Assert-Contract([bool]$condition, [string]$message) {
    $script:assertions++
    if (-not $condition) { throw $message }
}
function Get-LocalType($instruction, $body) {
    switch ($instruction.OpCode.Code.ToString()) {
        'Ldloc_0' { return $body.Variables[0].VariableType.FullName }
        'Ldloc_1' { return $body.Variables[1].VariableType.FullName }
        'Ldloc_2' { return $body.Variables[2].VariableType.FullName }
        'Ldloc_3' { return $body.Variables[3].VariableType.FullName }
        'Ldloc' { return $instruction.Operand.VariableType.FullName }
        'Ldloc_S' { return $instruction.Operand.VariableType.FullName }
        default { return '' }
    }
}
try {
    $pieceType = $moduleAssembly.MainModule.Types | Where-Object FullName -EQ 'WearNTear'
    Assert-Contract ($null -ne $pieceType) 'WearNTear is missing'
    $colliderField = $pieceType.Fields | Where-Object Name -EQ 'm_colliders'
    Assert-Contract ($colliderField.IsPrivate -and $colliderField.FieldType.FullName -eq 'UnityEngine.Collider[]') 'm_colliders field contract changed'
    foreach ($methodName in @('UpdateSupport')) {
        $method = @($pieceType.Methods | Where-Object { $_.Name -eq $methodName -and $_.Parameters.Count -eq 0 })
        Assert-Contract ($method.Count -eq 1 -and $method[0].IsPrivate -and $method[0].ReturnType.FullName -eq 'System.Void' -and $method[0].HasBody) "$methodName contract changed"
    }
    $target = $pieceType.Methods | Where-Object Name -EQ 'UpdateSupport'
    $lookups = 0
    $contains = 0
    $instructions = $target.Body.Instructions
    for ($i = 0; $i -lt $instructions.Count; $i++) {
        $instruction = $instructions[$i]
        if ($instruction.OpCode.Code.ToString() -notin @('Call', 'Callvirt')) { continue }
        $operand = $instruction.Operand
        if ($operand.Name -eq 'GetComponentInParent' -and $operand.DeclaringType.FullName -eq 'UnityEngine.Component') {
            Assert-Contract ($operand.GenericArguments.Count -eq 1 -and $operand.GenericArguments[0].FullName -eq 'WearNTear') 'Unexpected hierarchy generic type'
            Assert-Contract ($i -gt 0 -and (Get-LocalType $instructions[$i - 1] $target.Body) -eq 'UnityEngine.Collider') 'Hierarchy receiver is not a Collider local'
            $lookups++
        }
        elseif ($operand.Name -eq 'Contains' -and $operand.DeclaringType.FullName -eq 'System.Linq.Enumerable') {
            Assert-Contract ($operand.GenericArguments.Count -eq 1 -and $operand.GenericArguments[0].FullName -eq 'UnityEngine.Collider' -and $operand.Parameters.Count -eq 2) 'Unexpected Contains signature'
            Assert-Contract ($i -ge 3 -and $instructions[$i - 3].OpCode.Code.ToString() -eq 'Ldarg_0' -and
                $instructions[$i - 2].OpCode.Code.ToString() -eq 'Ldfld' -and
                $instructions[$i - 2].Operand.FullName -eq $colliderField.FullName -and
                (Get-LocalType $instructions[$i - 1] $target.Body) -eq 'UnityEngine.Collider') 'Own-collider stack contract changed'
            $contains++
        }
    }
    Assert-Contract ($lookups -eq 2 -and $contains -eq 2) 'Expected exactly two hierarchy and two own-collider sites'
    $center = @($pieceType.Methods | Where-Object { $_.Name -eq 'GetCOM' -and $_.Parameters.Count -eq 0 })
    Assert-Contract ($center.Count -eq 1 -and $center[0].IsPrivate -and $center[0].ReturnType.FullName -eq 'UnityEngine.Vector3') 'GetCOM signature changed'
    $body = $center[0].Body
    $centerCodes = @($body.Instructions | Where-Object { $_.OpCode.Code.ToString() -ne 'Nop' })
    $opcodes = ($centerCodes | ForEach-Object { $_.OpCode.Code.ToString() }) -join ','
    Assert-Contract ($opcodes -ceq 'Ldarg_0,Call,Callvirt,Ldarg_0,Call,Callvirt,Ldarg_0,Ldfld,Call,Call,Ret' -and $body.ExceptionHandlers.Count -eq 0) 'GetCOM expression scaffold changed'
    Assert-Contract ($centerCodes[1].Operand.FullName -ceq 'UnityEngine.Transform UnityEngine.Component::get_transform()' -and
        $centerCodes[4].Operand.FullName -ceq $centerCodes[1].Operand.FullName) 'GetCOM transform reads changed'
    Assert-Contract ($centerCodes[2].Operand.FullName -ceq 'UnityEngine.Vector3 UnityEngine.Transform::get_position()' -and
        $centerCodes[5].Operand.FullName -ceq 'UnityEngine.Quaternion UnityEngine.Transform::get_rotation()') 'GetCOM position/rotation ordering changed'
    Assert-Contract ($centerCodes[7].Operand.FullName -ceq 'UnityEngine.Vector3 WearNTear::m_comOffset' -and
        $centerCodes[8].Operand.FullName -ceq 'UnityEngine.Vector3 UnityEngine.Quaternion::op_Multiply(UnityEngine.Quaternion,UnityEngine.Vector3)' -and
        $centerCodes[9].Operand.FullName -ceq 'UnityEngine.Vector3 UnityEngine.Vector3::op_Addition(UnityEngine.Vector3,UnityEngine.Vector3)') 'GetCOM arithmetic changed'
    Write-Output "PASS: $script:assertions original support metadata/IL contracts; MVID=$($moduleAssembly.MainModule.Mvid)"
}
finally { $moduleAssembly.Dispose() }
