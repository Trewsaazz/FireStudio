-- run: select * from "Mixed Case" (3)
create procedure "Mixed Case" ("Input Value" integer) returns ("Output Value" integer)
as
declare variable "My Var" integer;
begin
  "My Var" = "Input Value" * 2;
  "Output Value" = "My Var" + 1;
  suspend;
end
